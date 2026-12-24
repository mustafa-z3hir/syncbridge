package dev.syncbridge.agent.service

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.os.Build
import android.provider.Settings
import androidx.core.content.ContextCompat
import dev.syncbridge.agent.protocol.AdbStatus
import java.net.Inet4Address
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference

class AdbHelper(private val context: Context) {

    private val appContext = context.applicationContext
    private val nsdManager: NsdManager? =
        appContext.getSystemService(Context.NSD_SERVICE) as? NsdManager

    private val discoveredPort = AtomicInteger(0)
    private val discoveredIp = AtomicReference("")
    private var discoveryListener: NsdManager.DiscoveryListener? = null

    fun hasWriteSecureSettings(): Boolean =
        ContextCompat.checkSelfPermission(
            appContext,
            Manifest.permission.WRITE_SECURE_SETTINGS,
        ) == PackageManager.PERMISSION_GRANTED

    fun isAdbWifiEnabled(): Boolean = try {
        Settings.Global.getInt(appContext.contentResolver, "adb_wifi_enabled", 0) == 1
    } catch (_: Exception) {
        false
    }

    fun enableAdbWifiIfPermitted(): Boolean {
        if (!hasWriteSecureSettings()) return false
        if (!isWifiConnected()) return false
        return try {
            Settings.Global.putInt(appContext.contentResolver, "adb_wifi_enabled", 1)
            startDiscovery()
            true
        } catch (_: Exception) {
            false
        }
    }

    fun getStatus(): AdbStatus {
        val enabled = isAdbWifiEnabled()
        val ip = discoveredIp.get().ifEmpty { getLocalWifiIp() }
        val port = if (enabled) discoveredPort.get() else 0
        return AdbStatus(
            wifiEnabled = enabled,
            ip = ip,
            port = port,
        )
    }

    fun startDiscovery() {
        val manager = nsdManager ?: return
        if (discoveryListener != null) return
        val listener = object : NsdManager.DiscoveryListener {
            override fun onDiscoveryStarted(regType: String) {}
            override fun onServiceFound(service: NsdServiceInfo) {
                if (service.serviceType.contains("_adb-tls-connect")) {
                    resolveService(manager, service)
                }
            }
            override fun onServiceLost(service: NsdServiceInfo) {
                discoveredPort.set(0)
            }
            override fun onDiscoveryStopped(serviceType: String) {
                discoveryListener = null
            }
            override fun onStartDiscoveryFailed(serviceType: String, errorCode: Int) {
                discoveryListener = null
            }
            override fun onStopDiscoveryFailed(serviceType: String, errorCode: Int) {
                discoveryListener = null
            }
        }
        discoveryListener = listener
        try {
            manager.discoverServices("_adb-tls-connect._tcp.", NsdManager.PROTOCOL_DNS_SD, listener)
        } catch (_: Exception) {
            discoveryListener = null
        }
    }

    fun stopDiscovery() {
        val listener = discoveryListener ?: return
        discoveryListener = null
        try {
            nsdManager?.stopServiceDiscovery(listener)
        } catch (_: Exception) {
        }
    }

    @Suppress("DEPRECATION")
    private fun resolveService(manager: NsdManager, service: NsdServiceInfo) {
        try {
            manager.resolveService(service, object : NsdManager.ResolveListener {
                override fun onResolveFailed(serviceInfo: NsdServiceInfo, errorCode: Int) {}
                override fun onServiceResolved(serviceInfo: NsdServiceInfo) {
                    if (serviceInfo.port > 0) {
                        discoveredPort.set(serviceInfo.port)
                    }
                    val hostAddr = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
                        serviceInfo.hostAddresses.firstOrNull { it is Inet4Address }?.hostAddress
                            ?: serviceInfo.hostAddresses.firstOrNull()?.hostAddress
                    } else {
                        serviceInfo.host?.hostAddress
                    }
                    if (!hostAddr.isNullOrBlank()) {
                        discoveredIp.set(hostAddr)
                    }
                }
            })
        } catch (_: Exception) {
        }
    }

    private fun isWifiConnected(): Boolean {
        val cm = appContext.getSystemService(Context.CONNECTIVITY_SERVICE) as? ConnectivityManager ?: return false
        val active = cm.activeNetwork ?: return false
        val caps = cm.getNetworkCapabilities(active) ?: return false
        return caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)
    }

    private fun getLocalWifiIp(): String {
        val cm = appContext.getSystemService(Context.CONNECTIVITY_SERVICE) as? ConnectivityManager ?: return ""
        val active = cm.activeNetwork ?: return ""
        val lp = cm.getLinkProperties(active) ?: return ""
        return lp.linkAddresses
            .map { it.address }
            .firstOrNull { it is Inet4Address && !it.isLoopbackAddress }
            ?.hostAddress
            .orEmpty()
    }
}
