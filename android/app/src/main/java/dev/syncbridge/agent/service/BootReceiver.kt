package dev.syncbridge.agent.service

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.os.UserManager
import dev.syncbridge.agent.crypto.CredentialStore

class BootReceiver : BroadcastReceiver() {

    override fun onReceive(context: Context, intent: Intent?) {
        val action = intent?.action ?: return
        when (action) {
            Intent.ACTION_LOCKED_BOOT_COMPLETED -> {
                // Credentials are in credential-encrypted storage and Keystore keys require user unlock.
                // Wait for ACTION_USER_UNLOCKED or BOOT_COMPLETED.
            }
            Intent.ACTION_USER_UNLOCKED,
            Intent.ACTION_BOOT_COMPLETED,
            Intent.ACTION_MY_PACKAGE_REPLACED -> {
                val um = context.getSystemService(Context.USER_SERVICE) as? UserManager
                if (um != null && !um.isUserUnlocked) return

                val store = CredentialStore(context)
                if (store.isAutoEnableAdbWifi()) {
                    AdbHelper(context).enableAdbWifiIfPermitted()
                }
                if (store.getPairedPcs().isNotEmpty()) {
                    try {
                        SyncBridgeService.startService(
                            context,
                            fromBoot = action == Intent.ACTION_BOOT_COMPLETED,
                        )
                    } catch (_: Exception) {
                        // On Android 14/15, OEM or background FGS restrictions may block boot start;
                        // service will start when the user opens the app or via notification.
                    }
                }
            }
        }
    }
}
