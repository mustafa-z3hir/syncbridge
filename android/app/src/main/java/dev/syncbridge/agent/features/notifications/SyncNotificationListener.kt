package dev.syncbridge.agent.features.notifications

import android.app.Notification
import android.app.RemoteInput
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.drawable.BitmapDrawable
import android.graphics.drawable.Drawable
import android.os.Bundle
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import android.util.Base64
import dev.syncbridge.agent.protocol.NotificationActionDto
import dev.syncbridge.agent.protocol.NotificationItemDto
import java.io.ByteArrayOutputStream
import java.lang.ref.WeakReference

class SyncNotificationListener : NotificationListenerService() {

    interface Listener {
        fun onNotificationPosted(item: NotificationItemDto)
        fun onNotificationRemoved(key: String)
    }

    override fun onListenerConnected() {
        super.onListenerConnected()
        instanceRef = WeakReference(this)
    }

    override fun onListenerDisconnected() {
        super.onListenerDisconnected()
        if (instanceRef?.get() === this) {
            instanceRef = null
        }
    }

    override fun onNotificationPosted(sbn: StatusBarNotification?) {
        if (sbn == null) return
        val dto = toDto(sbn) ?: return
        eventListener?.onNotificationPosted(dto)
    }

    override fun onNotificationRemoved(sbn: StatusBarNotification?) {
        if (sbn == null) return
        if (shouldIgnore(sbn)) return
        eventListener?.onNotificationRemoved(sbn.key)
    }

    fun snapshot(): List<NotificationItemDto> {
        val current = try {
            activeNotifications
        } catch (_: Exception) {
            null
        } ?: return emptyList()
        return current.mapNotNull { toDto(it) }
    }

    fun reply(key: String, actionIndex: Int, text: String): Pair<Boolean, String?> {
        val sbn = findSbn(key) ?: return false to "not_found"
        val actions = sbn.notification.actions ?: return false to "no_actions"
        val action = actions.getOrNull(actionIndex) ?: return false to "invalid_action"
        val remoteInputs = action.remoteInputs
        if (remoteInputs.isNullOrEmpty()) return false to "no_remote_input"
        val pendingIntent = action.actionIntent ?: return false to "no_pending_intent"

        return try {
            val fillIntent = Intent()
            val bundle = Bundle()
            for (ri in remoteInputs) {
                bundle.putCharSequence(ri.resultKey, text)
            }
            RemoteInput.addResultsToIntent(remoteInputs, fillIntent, bundle)
            pendingIntent.send(this, 0, fillIntent)
            true to null
        } catch (e: Exception) {
            false to (e.message ?: "send_failed")
        }
    }

    fun triggerAction(key: String, actionIndex: Int): Pair<Boolean, String?> {
        val sbn = findSbn(key) ?: return false to "not_found"
        val actions = sbn.notification.actions ?: return false to "no_actions"
        val action = actions.getOrNull(actionIndex) ?: return false to "invalid_action"
        val pendingIntent = action.actionIntent ?: return false to "no_pending_intent"
        return try {
            pendingIntent.send()
            true to null
        } catch (e: Exception) {
            false to (e.message ?: "send_failed")
        }
    }

    fun dismiss(key: String): Pair<Boolean, String?> {
        return try {
            cancelNotification(key)
            true to null
        } catch (e: Exception) {
            false to (e.message ?: "dismiss_failed")
        }
    }

    private fun findSbn(key: String): StatusBarNotification? {
        return try {
            activeNotifications?.firstOrNull { it.key == key }
        } catch (_: Exception) {
            null
        }
    }

    private fun shouldIgnore(sbn: StatusBarNotification): Boolean {
        if (sbn.packageName == packageName) return true
        val flags = sbn.notification.flags
        if ((flags and Notification.FLAG_ONGOING_EVENT) != 0) return true
        if ((flags and Notification.FLAG_FOREGROUND_SERVICE) != 0) return true
        if ((flags and Notification.FLAG_GROUP_SUMMARY) != 0) return true
        return false
    }

    private fun toDto(sbn: StatusBarNotification): NotificationItemDto? {
        if (shouldIgnore(sbn)) return null
        val notif = sbn.notification
        val extras = notif.extras ?: Bundle.EMPTY

        val title = extras.getCharSequence(Notification.EXTRA_TITLE)?.toString().orEmpty()
        val bigText = extras.getCharSequence(Notification.EXTRA_BIG_TEXT)?.toString()
        val text = (bigText ?: extras.getCharSequence(Notification.EXTRA_TEXT)?.toString()).orEmpty()
        if (title.isBlank() && text.isBlank()) return null

        val appLabel = try {
            val ai = packageManager.getApplicationInfo(sbn.packageName, 0)
            packageManager.getApplicationLabel(ai).toString()
        } catch (_: Exception) {
            sbn.packageName
        }

        val actions = notif.actions?.mapIndexed { idx, act ->
            NotificationActionDto(
                index = idx,
                title = act.title?.toString().orEmpty(),
                reply = !act.remoteInputs.isNullOrEmpty(),
            )
        } ?: emptyList()

        val iconBase64 = extractIconBase64(notif)

        return NotificationItemDto(
            key = sbn.key,
            pkg = sbn.packageName,
            app = appLabel,
            title = title,
            text = text,
            time = sbn.postTime,
            actions = actions,
            iconBase64 = iconBase64,
        )
    }

    private fun extractIconBase64(notif: Notification): String? {
        val drawable: Drawable = try {
            notif.getLargeIcon()?.loadDrawable(this)
                ?: notif.smallIcon?.loadDrawable(this)
        } catch (_: Exception) {
            null
        } ?: return null

        val bitmap = drawableToScaledBitmap(drawable, maxDim = 64) ?: return null
        return try {
            val out = ByteArrayOutputStream()
            bitmap.compress(Bitmap.CompressFormat.PNG, 100, out)
            Base64.encodeToString(out.toByteArray(), Base64.NO_WRAP)
        } catch (_: Exception) {
            null
        } finally {
            bitmap.recycle()
        }
    }

    private fun drawableToScaledBitmap(drawable: Drawable, maxDim: Int): Bitmap? {
        if (drawable is BitmapDrawable && drawable.bitmap != null) {
            val src = drawable.bitmap
            if (src.width <= maxDim && src.height <= maxDim) {
                return src.copy(Bitmap.Config.ARGB_8888, false)
            }
            val scale = maxDim.toFloat() / maxOf(src.width, src.height).toFloat()
            val w = (src.width * scale).toInt().coerceAtLeast(1)
            val h = (src.height * scale).toInt().coerceAtLeast(1)
            return Bitmap.createScaledBitmap(src, w, h, true)
        }
        val rawW = drawable.intrinsicWidth.takeIf { it > 0 } ?: maxDim
        val rawH = drawable.intrinsicHeight.takeIf { it > 0 } ?: maxDim
        val scale = minOf(1f, maxDim.toFloat() / maxOf(rawW, rawH).toFloat())
        val w = (rawW * scale).toInt().coerceAtLeast(1)
        val h = (rawH * scale).toInt().coerceAtLeast(1)
        val bmp = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888)
        val canvas = Canvas(bmp)
        drawable.setBounds(0, 0, w, h)
        drawable.draw(canvas)
        return bmp
    }

    companion object {
        @Volatile
        private var instanceRef: WeakReference<SyncNotificationListener>? = null

        @Volatile
        var eventListener: Listener? = null

        fun getInstance(): SyncNotificationListener? = instanceRef?.get()
    }
}
