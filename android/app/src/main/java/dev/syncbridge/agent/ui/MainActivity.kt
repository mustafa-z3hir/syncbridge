package dev.syncbridge.agent.ui

import android.Manifest
import android.annotation.SuppressLint
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.ServiceConnection
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.IBinder
import android.provider.Settings
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import dev.syncbridge.agent.R
import dev.syncbridge.agent.crypto.CredentialStore
import dev.syncbridge.agent.crypto.PairedPc
import dev.syncbridge.agent.protocol.DeepLinkParser
import dev.syncbridge.agent.protocol.PairingRequest
import dev.syncbridge.agent.service.AdbHelper
import dev.syncbridge.agent.service.PairingResultState
import dev.syncbridge.agent.service.PcConnState
import dev.syncbridge.agent.service.SyncBridgeService
import dev.syncbridge.agent.util.DetailedPermissionState
import dev.syncbridge.agent.util.PermissionHelper

class MainActivity : ComponentActivity() {

    private val pendingPairRequest = mutableStateOf<PairingRequest?>(null)
    private val serviceRef = mutableStateOf<SyncBridgeService?>(null)
    private var bound = false

    private val serviceConnection = object : ServiceConnection {
        override fun onServiceConnected(name: ComponentName?, binder: IBinder?) {
            val local = binder as? SyncBridgeService.LocalBinder
            serviceRef.value = local?.getService()
        }

        override fun onServiceDisconnected(name: ComponentName?) {
            serviceRef.value = null
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        handleIntent(intent)
        SyncBridgeService.startService(this)
        bindService(Intent(this, SyncBridgeService::class.java), serviceConnection, Context.BIND_AUTO_CREATE)
        bound = true

        setContent {
            MaterialTheme {
                SyncBridgeScreen(
                    service = serviceRef.value,
                    pendingPair = pendingPairRequest.value,
                    onClearPendingPair = {
                        pendingPairRequest.value = null
                        serviceRef.value?.resetPairingState()
                    },
                )
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        handleIntent(intent)
    }

    override fun onDestroy() {
        if (bound) {
            unbindService(serviceConnection)
            bound = false
        }
        super.onDestroy()
    }

    private fun handleIntent(intent: Intent?) {
        val dataStr = intent?.dataString ?: return
        val parsed = DeepLinkParser.parse(dataStr)
        if (parsed != null) {
            pendingPairRequest.value = parsed
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun SyncBridgeScreen(
    service: SyncBridgeService?,
    pendingPair: PairingRequest?,
    onClearPendingPair: () -> Unit,
) {
    val context = LocalContext.current
    val lifecycleOwner = LocalLifecycleOwner.current
    val credStore = remember { CredentialStore(context) }
    val adbHelper = remember { AdbHelper(context) }

    var pairedPcs by remember { mutableStateOf(credStore.getPairedPcs()) }
    var permState by remember { mutableStateOf(PermissionHelper.inspect(context)) }
    var autoAdbWifi by remember { mutableStateOf(credStore.isAutoEnableAdbWifi()) }

    val connStates by (service?.connectionStates?.collectAsState()
        ?: remember { mutableStateOf(emptyMap<String, PcConnState>()) })
    val pairingState by (service?.pairingState?.collectAsState()
        ?: remember { mutableStateOf(PairingResultState.Idle) })

    fun refreshAll() {
        pairedPcs = credStore.getPairedPcs()
        permState = PermissionHelper.inspect(context)
        autoAdbWifi = credStore.isAutoEnableAdbWifi()
        service?.broadcastStatusToAll()
    }

    DisposableEffect(lifecycleOwner) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) {
                refreshAll()
            }
        }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }

    val notifPermLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) { refreshAll() }

    val mediaPermLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestMultiplePermissions()
    ) { refreshAll() }

    if (pendingPair != null) {
        PairingConfirmDialog(
            request = pendingPair,
            pairingState = pairingState,
            onConfirm = { service?.pairWithPc(pendingPair) },
            onDismiss = {
                refreshAll()
                onClearPendingPair()
            },
        )
    }

    Scaffold(
        topBar = {
            TopAppBar(title = { Text(stringResource(R.string.app_name)) })
        }
    ) { innerPadding ->
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(innerPadding)
                .verticalScroll(rememberScrollState())
                .padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(16.dp),
        ) {
            // Paired PCs section
            Text(
                text = stringResource(R.string.section_paired_pcs),
                style = MaterialTheme.typography.titleMedium,
                fontWeight = FontWeight.Bold,
            )
            if (pairedPcs.isEmpty()) {
                Card(modifier = Modifier.fillMaxWidth()) {
                    Text(
                        text = stringResource(R.string.no_paired_pcs),
                        modifier = Modifier.padding(16.dp),
                        style = MaterialTheme.typography.bodyMedium,
                    )
                }
            } else {
                pairedPcs.forEach { pc ->
                    PairedPcCard(
                        pc = pc,
                        state = connStates[pc.deviceId] ?: PcConnState.DISCONNECTED,
                        onForget = {
                            service?.forgetPc(pc.deviceId)
                            refreshAll()
                        },
                    )
                }
            }

            // Wireless ADB section
            Text(
                text = stringResource(R.string.section_adb),
                style = MaterialTheme.typography.titleMedium,
                fontWeight = FontWeight.Bold,
            )
            Card(modifier = Modifier.fillMaxWidth()) {
                Column(modifier = Modifier.padding(16.dp)) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.SpaceBetween,
                    ) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                text = stringResource(R.string.adb_auto_toggle),
                                style = MaterialTheme.typography.titleSmall,
                            )
                            Text(
                                text = stringResource(R.string.adb_auto_desc),
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                            )
                        }
                        Spacer(Modifier.width(8.dp))
                        Switch(
                            checked = autoAdbWifi,
                            onCheckedChange = { checked ->
                                autoAdbWifi = checked
                                credStore.setAutoEnableAdbWifi(checked)
                                if (checked) adbHelper.enableAdbWifiIfPermitted()
                                service?.broadcastStatusToAll()
                            },
                        )
                    }
                    Spacer(Modifier.height(8.dp))
                    Text(
                        text = if (permState.writeSecureSettings) {
                            stringResource(R.string.adb_perm_granted)
                        } else {
                            stringResource(R.string.adb_perm_missing)
                        },
                        style = MaterialTheme.typography.labelMedium,
                        color = if (permState.writeSecureSettings) Color(0xFF2E7D32) else MaterialTheme.colorScheme.error,
                    )
                }
            }

            // Permission Wizard
            Text(
                text = stringResource(R.string.section_permissions),
                style = MaterialTheme.typography.titleMedium,
                fontWeight = FontWeight.Bold,
            )
            PermissionWizardSection(
                permState = permState,
                onOpenNotifListener = {
                    context.startActivity(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS))
                },
                onRequestPostNotif = {
                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                        notifPermLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
                    }
                },
                onRequestBattery = {
                    requestIgnoreBatteryOptimizations(context)
                },
                onOpenAccessibility = {
                    context.startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS))
                },
                onRequestMedia = {
                    val perms = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                        arrayOf(
                            Manifest.permission.READ_MEDIA_IMAGES,
                            Manifest.permission.READ_MEDIA_VIDEO,
                            Manifest.permission.READ_MEDIA_AUDIO,
                        )
                    } else {
                        arrayOf(Manifest.permission.READ_EXTERNAL_STORAGE)
                    }
                    mediaPermLauncher.launch(perms)
                },
                onOpenOverlay = {
                    val intent = Intent(
                        Settings.ACTION_MANAGE_OVERLAY_PERMISSION,
                        Uri.parse("package:${context.packageName}"),
                    )
                    context.startActivity(intent)
                },
            )

            // Restricted settings card (Android 13+)
            Card(
                modifier = Modifier.fillMaxWidth(),
                colors = CardDefaults.cardColors(
                    containerColor = MaterialTheme.colorScheme.secondaryContainer,
                ),
            ) {
                Column(modifier = Modifier.padding(16.dp)) {
                    Text(
                        text = stringResource(R.string.restricted_title),
                        style = MaterialTheme.typography.titleSmall,
                        fontWeight = FontWeight.Bold,
                    )
                    Spacer(Modifier.height(4.dp))
                    Text(
                        text = stringResource(R.string.restricted_desc),
                        style = MaterialTheme.typography.bodySmall,
                    )
                    Spacer(Modifier.height(8.dp))
                    OutlinedButton(
                        onClick = {
                            val intent = Intent(
                                Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                                Uri.parse("package:${context.packageName}"),
                            )
                            context.startActivity(intent)
                        }
                    ) {
                        Text(stringResource(R.string.btn_app_info))
                    }
                }
            }

            // OEM hints card
            Card(modifier = Modifier.fillMaxWidth()) {
                Column(modifier = Modifier.padding(16.dp)) {
                    Text(
                        text = stringResource(R.string.oem_title),
                        style = MaterialTheme.typography.titleSmall,
                        fontWeight = FontWeight.Bold,
                    )
                    Spacer(Modifier.height(4.dp))
                    Text(
                        text = stringResource(R.string.oem_desc),
                        style = MaterialTheme.typography.bodySmall,
                    )
                }
            }
        }
    }
}

@Composable
private fun PairedPcCard(
    pc: PairedPc,
    state: PcConnState,
    onForget: () -> Unit,
) {
    val stateLabel = when (state) {
        PcConnState.CONNECTED -> stringResource(R.string.state_connected)
        PcConnState.CONNECTING -> stringResource(R.string.state_connecting)
        PcConnState.DISCONNECTED -> stringResource(R.string.state_disconnected)
    }
    val stateColor = when (state) {
        PcConnState.CONNECTED -> Color(0xFF2E7D32)
        PcConnState.CONNECTING -> Color(0xFFEF6C00)
        PcConnState.DISCONNECTED -> MaterialTheme.colorScheme.error
    }

    Card(modifier = Modifier.fillMaxWidth()) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(16.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.SpaceBetween,
        ) {
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = pc.pcName,
                    style = MaterialTheme.typography.titleSmall,
                    fontWeight = FontWeight.Bold,
                )
                Text(
                    text = stateLabel,
                    style = MaterialTheme.typography.labelMedium,
                    color = stateColor,
                )
                Text(
                    text = pc.lastGoodHost ?: pc.hosts.firstOrNull().orEmpty(),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
            OutlinedButton(onClick = onForget) {
                Text(stringResource(R.string.btn_forget))
            }
        }
    }
}

@Composable
private fun PermissionWizardSection(
    permState: DetailedPermissionState,
    onOpenNotifListener: () -> Unit,
    onRequestPostNotif: () -> Unit,
    onRequestBattery: () -> Unit,
    onOpenAccessibility: () -> Unit,
    onRequestMedia: () -> Unit,
    onOpenOverlay: () -> Unit,
) {
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        PermissionRow(
            title = stringResource(R.string.perm_notif_listener_title),
            desc = stringResource(R.string.perm_notif_listener_desc),
            statusText = if (permState.notificationsListener) stringResource(R.string.status_granted) else stringResource(R.string.status_missing),
            granted = permState.notificationsListener,
            buttonText = stringResource(R.string.btn_open_settings),
            onClick = onOpenNotifListener,
        )
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            PermissionRow(
                title = stringResource(R.string.perm_post_notif_title),
                desc = stringResource(R.string.perm_post_notif_desc),
                statusText = if (permState.postNotifications) stringResource(R.string.status_granted) else stringResource(R.string.status_missing),
                granted = permState.postNotifications,
                buttonText = stringResource(R.string.btn_grant),
                onClick = onRequestPostNotif,
            )
        }
        PermissionRow(
            title = stringResource(R.string.perm_battery_title),
            desc = stringResource(R.string.perm_battery_desc),
            statusText = if (permState.batteryUnrestricted) stringResource(R.string.status_granted) else stringResource(R.string.status_missing),
            granted = permState.batteryUnrestricted,
            buttonText = stringResource(R.string.btn_grant),
            onClick = onRequestBattery,
        )
        PermissionRow(
            title = stringResource(R.string.perm_accessibility_title),
            desc = stringResource(R.string.perm_accessibility_desc),
            statusText = if (permState.accessibility) stringResource(R.string.status_granted) else stringResource(R.string.status_missing),
            granted = permState.accessibility,
            buttonText = stringResource(R.string.btn_open_settings),
            onClick = onOpenAccessibility,
        )
        val mediaStatusText = when {
            permState.mediaFull -> stringResource(R.string.status_granted)
            permState.mediaPartial -> stringResource(R.string.status_partial)
            else -> stringResource(R.string.status_missing)
        }
        PermissionRow(
            title = stringResource(R.string.perm_media_title),
            desc = stringResource(R.string.perm_media_desc),
            statusText = mediaStatusText,
            granted = permState.mediaFull || permState.mediaPartial,
            buttonText = stringResource(R.string.btn_grant),
            onClick = onRequestMedia,
        )
        PermissionRow(
            title = stringResource(R.string.perm_overlay_title),
            desc = stringResource(R.string.perm_overlay_desc),
            statusText = if (permState.overlay) stringResource(R.string.status_granted) else stringResource(R.string.status_missing),
            granted = permState.overlay,
            buttonText = stringResource(R.string.btn_open_settings),
            onClick = onOpenOverlay,
        )
    }
}

@Composable
private fun PermissionRow(
    title: String,
    desc: String,
    statusText: String,
    granted: Boolean,
    buttonText: String,
    onClick: () -> Unit,
) {
    Card(modifier = Modifier.fillMaxWidth()) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(12.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Column(modifier = Modifier.weight(1f)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        text = title,
                        style = MaterialTheme.typography.titleSmall,
                        modifier = Modifier.weight(1f, fill = false),
                    )
                    Spacer(Modifier.width(8.dp))
                    Surface(
                        color = if (granted) Color(0xFFE8F5E9) else Color(0xFFFFEBEE),
                        shape = MaterialTheme.shapes.small,
                    ) {
                        Text(
                            text = statusText,
                            color = if (granted) Color(0xFF2E7D32) else Color(0xFFC62828),
                            style = MaterialTheme.typography.labelSmall,
                            modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp),
                        )
                    }
                }
                Spacer(Modifier.height(2.dp))
                Text(
                    text = desc,
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
            Spacer(Modifier.width(8.dp))
            Button(onClick = onClick) {
                Text(buttonText)
            }
        }
    }
}

@Composable
private fun PairingConfirmDialog(
    request: PairingRequest,
    pairingState: PairingResultState,
    onConfirm: () -> Unit,
    onDismiss: () -> Unit,
) {
    AlertDialog(
        onDismissRequest = {
            if (pairingState !is PairingResultState.InProgress) onDismiss()
        },
        title = {
            Text(stringResource(R.string.pair_dialog_title, request.pcName))
        },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(stringResource(R.string.pair_dialog_hosts, request.hosts.joinToString(", ")))
                Text(stringResource(R.string.pair_dialog_fp, request.fingerprint.take(16)))
                when (pairingState) {
                    is PairingResultState.InProgress -> {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            CircularProgressIndicator(modifier = Modifier.width(20.dp).height(20.dp))
                            Spacer(Modifier.width(8.dp))
                            Text(stringResource(R.string.pair_in_progress))
                        }
                    }
                    is PairingResultState.Success -> {
                        Text(
                            text = stringResource(R.string.pair_success, pairingState.pcName),
                            color = Color(0xFF2E7D32),
                            fontWeight = FontWeight.Bold,
                        )
                    }
                    is PairingResultState.Error -> {
                        Text(
                            text = pairingState.message,
                            color = MaterialTheme.colorScheme.error,
                        )
                    }
                    PairingResultState.Idle -> {}
                }
            }
        },
        confirmButton = {
            when (pairingState) {
                is PairingResultState.Success -> {
                    Button(onClick = onDismiss) { Text("OK") }
                }
                is PairingResultState.InProgress -> {}
                else -> {
                    Button(onClick = onConfirm) {
                        Text(stringResource(R.string.pair_confirm_btn))
                    }
                }
            }
        },
        dismissButton = {
            if (pairingState !is PairingResultState.InProgress && pairingState !is PairingResultState.Success) {
                TextButton(onClick = onDismiss) {
                    Text(stringResource(R.string.pair_cancel_btn))
                }
            }
        },
    )
}

@SuppressLint("BatteryLife")
private fun requestIgnoreBatteryOptimizations(context: Context) {
    try {
        val intent = Intent(
            Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS,
            Uri.parse("package:${context.packageName}"),
        )
        context.startActivity(intent)
    } catch (_: Exception) {
        context.startActivity(Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS))
    }
}
