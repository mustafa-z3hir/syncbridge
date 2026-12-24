package dev.syncbridge.agent.features.input

import android.accessibilityservice.AccessibilityService
import android.accessibilityservice.GestureDescription
import android.graphics.Path
import android.os.Build
import android.os.Bundle
import android.util.DisplayMetrics
import android.view.WindowManager
import android.view.accessibility.AccessibilityEvent
import android.view.accessibility.AccessibilityNodeInfo
import dev.syncbridge.agent.protocol.CoordinateMapper
import dev.syncbridge.agent.protocol.IncomingMessage
import java.lang.ref.WeakReference

class SyncAccessibilityService : AccessibilityService() {

    override fun onServiceConnected() {
        super.onServiceConnected()
        instanceRef = WeakReference(this)
    }

    override fun onDestroy() {
        super.onDestroy()
        if (instanceRef?.get() === this) {
            instanceRef = null
        }
    }

    override fun onAccessibilityEvent(event: AccessibilityEvent?) {
        // No passive event logging; actions are only performed on explicit remote commands.
    }

    override fun onInterrupt() {}

    fun handleInput(msg: IncomingMessage): Boolean {
        return when (msg) {
            is IncomingMessage.Tap -> performTap(msg.x, msg.y, 50L)
            is IncomingMessage.LongPress -> performTap(msg.x, msg.y, msg.ms)
            is IncomingMessage.Swipe -> performSwipe(msg.x1, msg.y1, msg.x2, msg.y2, msg.ms)
            is IncomingMessage.Scroll -> performScroll(msg.x, msg.y, msg.dy)
            is IncomingMessage.Key -> performKey(msg.key)
            is IncomingMessage.TextAppend -> setFocusedText(msg.text, append = true)
            is IncomingMessage.TextSet -> setFocusedText(msg.text, append = false)
            is IncomingMessage.Backspace -> performBackspace()
            is IncomingMessage.Enter -> performEnter()
            else -> false
        }
    }

    private fun displaySize(): Pair<Int, Int> {
        val wm = getSystemService(WINDOW_SERVICE) as WindowManager
        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            val bounds = wm.currentWindowMetrics.bounds
            bounds.width().coerceAtLeast(1) to bounds.height().coerceAtLeast(1)
        } else {
            val dm = DisplayMetrics()
            @Suppress("DEPRECATION")
            wm.defaultDisplay.getRealMetrics(dm)
            dm.widthPixels.coerceAtLeast(1) to dm.heightPixels.coerceAtLeast(1)
        }
    }

    private fun performTap(normX: Float, normY: Float, durationMs: Long): Boolean {
        val (w, h) = displaySize()
        val pt = CoordinateMapper.mapNormalized(normX, normY, w, h)
        val path = Path().apply { moveTo(pt.x, pt.y) }
        val stroke = GestureDescription.StrokeDescription(path, 0L, durationMs.coerceIn(20L, 5000L))
        return dispatchGesture(GestureDescription.Builder().addStroke(stroke).build(), null, null)
    }

    private fun performSwipe(
        x1: Float,
        y1: Float,
        x2: Float,
        y2: Float,
        durationMs: Long,
    ): Boolean {
        val (w, h) = displaySize()
        val p1 = CoordinateMapper.mapNormalized(x1, y1, w, h)
        val p2 = CoordinateMapper.mapNormalized(x2, y2, w, h)
        val path = Path().apply {
            moveTo(p1.x, p1.y)
            lineTo(p2.x, p2.y)
        }
        val stroke = GestureDescription.StrokeDescription(path, 0L, durationMs.coerceIn(50L, 5000L))
        return dispatchGesture(GestureDescription.Builder().addStroke(stroke).build(), null, null)
    }

    private fun performScroll(normX: Float, normY: Float, dy: Float): Boolean {
        if (dy == 0f) return true
        val delta = (0.18f * dy.coerceIn(-3f, 3f)).coerceIn(-0.45f, 0.45f)
        // dy > 0 => content moves up (finger swipes up: from y + |delta| to y - |delta|)
        val startY = (normY + delta * 0.5f).coerceIn(0.05f, 0.95f)
        val endY = (normY - delta * 0.5f).coerceIn(0.05f, 0.95f)
        return performSwipe(normX, startY, normX, endY, 180L)
    }

    private fun performKey(key: String): Boolean {
        val action = when (key.lowercase()) {
            "back" -> GLOBAL_ACTION_BACK
            "home" -> GLOBAL_ACTION_HOME
            "recents" -> GLOBAL_ACTION_RECENTS
            "notifications" -> GLOBAL_ACTION_NOTIFICATIONS
            "quick_settings" -> GLOBAL_ACTION_QUICK_SETTINGS
            "lock_screen" -> if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) GLOBAL_ACTION_LOCK_SCREEN else return false
            "screenshot" -> if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) GLOBAL_ACTION_TAKE_SCREENSHOT else return false
            else -> return false
        }
        return performGlobalAction(action)
    }

    private fun findFocusedEditableNode(): AccessibilityNodeInfo? {
        val root = rootInActiveWindow ?: return null
        val focused = root.findFocus(AccessibilityNodeInfo.FOCUS_INPUT) ?: return null
        if (focused.isEditable) return focused
        return null
    }

    private fun setFocusedText(text: String, append: Boolean): Boolean {
        val node = findFocusedEditableNode() ?: return false
        return try {
            val newText = if (append) {
                val existing = node.text?.toString().orEmpty()
                // Avoid duplicating hint text if node is showing hint
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && node.isShowingHintText) {
                    text
                } else {
                    existing + text
                }
            } else {
                text
            }
            val args = Bundle().apply {
                putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, newText)
            }
            node.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, args)
        } finally {
            @Suppress("DEPRECATION")
            node.recycle()
        }
    }

    private fun performBackspace(): Boolean {
        val node = findFocusedEditableNode() ?: return false
        return try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && node.isShowingHintText) {
                return true
            }
            val existing = node.text?.toString().orEmpty()
            if (existing.isEmpty()) return true
            val newText = existing.dropLast(1)
            val args = Bundle().apply {
                putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, newText)
            }
            node.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, args)
        } finally {
            @Suppress("DEPRECATION")
            node.recycle()
        }
    }

    private fun performEnter(): Boolean {
        val node = findFocusedEditableNode() ?: return false
        return try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                node.performAction(AccessibilityNodeInfo.AccessibilityAction.ACTION_IME_ENTER.id)
            } else {
                node.performAction(AccessibilityNodeInfo.ACTION_CLICK)
            }
        } finally {
            @Suppress("DEPRECATION")
            node.recycle()
        }
    }

    companion object {
        @Volatile
        private var instanceRef: WeakReference<SyncAccessibilityService>? = null

        fun getInstance(): SyncAccessibilityService? = instanceRef?.get()
    }
}
