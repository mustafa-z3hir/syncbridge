package dev.syncbridge.agent.util

import android.Manifest
import android.accessibilityservice.AccessibilityServiceInfo
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import android.os.PowerManager
import android.provider.Settings
import android.view.accessibility.AccessibilityManager
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import dev.syncbridge.agent.features.input.SyncAccessibilityService
import dev.syncbridge.agent.protocol.PermissionsStatus

data class DetailedPermissionState(
    val notificationsListener: Boolean,
    val postNotifications: Boolean,
    val batteryUnrestricted: Boolean,
    val accessibility: Boolean,
    val mediaFull: Boolean,
    val mediaPartial: Boolean,
    val overlay: Boolean,
    val writeSecureSettings: Boolean,
) {
    fun toProtocol(): PermissionsStatus = PermissionsStatus(
        notifications = notificationsListener,
        accessibility = accessibility,
        batteryUnrestricted = batteryUnrestricted,
        media = mediaFull || mediaPartial,
        postNotifications = postNotifications,
        overlay = overlay,
        writeSecureSettings = writeSecureSettings,
    )
}

object PermissionHelper {

    fun inspect(context: Context): DetailedPermissionState {
        val notifListener = NotificationManagerCompat.getEnabledListenerPackages(context)
            .contains(context.packageName)

        val postNotif = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            hasPerm(context, Manifest.permission.POST_NOTIFICATIONS)
        } else {
            true
        }

        val pm = context.getSystemService(Context.POWER_SERVICE) as PowerManager
        val battery = pm.isIgnoringBatteryOptimizations(context.packageName)

        val accessibility = isAccessibilityEnabled(context)

        val mediaFull: Boolean
        val mediaPartial: Boolean
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            val img = hasPerm(context, Manifest.permission.READ_MEDIA_IMAGES)
            val vid = hasPerm(context, Manifest.permission.READ_MEDIA_VIDEO)
            val aud = hasPerm(context, Manifest.permission.READ_MEDIA_AUDIO)
            mediaFull = img && vid && aud
            val visualSelected = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
                hasPerm(context, Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED)
            } else {
                false
            }
            mediaPartial = !mediaFull && (img || vid || aud || visualSelected)
        } else {
            mediaFull = hasPerm(context, Manifest.permission.READ_EXTERNAL_STORAGE)
            mediaPartial = false
        }

        val overlay = Settings.canDrawOverlays(context)
        val writeSecure = hasPerm(context, Manifest.permission.WRITE_SECURE_SETTINGS)

        return DetailedPermissionState(
            notificationsListener = notifListener,
            postNotifications = postNotif,
            batteryUnrestricted = battery,
            accessibility = accessibility,
            mediaFull = mediaFull,
            mediaPartial = mediaPartial,
            overlay = overlay,
            writeSecureSettings = writeSecure,
        )
    }

    private fun hasPerm(context: Context, permission: String): Boolean =
        ContextCompat.checkSelfPermission(context, permission) == PackageManager.PERMISSION_GRANTED

    private fun isAccessibilityEnabled(context: Context): Boolean {
        val am = context.getSystemService(Context.ACCESSIBILITY_SERVICE) as? AccessibilityManager ?: return false
        val enabled = am.getEnabledAccessibilityServiceList(AccessibilityServiceInfo.FEEDBACK_ALL_MASK)
        val expectedClass = SyncAccessibilityService::class.java.name
        return enabled.any {
            val info = it.resolveInfo?.serviceInfo
            info?.packageName == context.packageName && info.name == expectedClass
        }
    }
}
