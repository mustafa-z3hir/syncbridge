package dev.syncbridge.agent.protocol

import org.json.JSONArray
import org.json.JSONObject

object ProtocolConstants {
    const val PROTOCOL_VERSION = 1
    const val HEARTBEAT_INTERVAL_MS = 20_000L
    const val FILE_CHUNK_SIZE = 256 * 1024
    const val MAX_FRAME_BYTES = 2 * 1024 * 1024
    const val SCREEN_DROP_GRACE_MS = 30_000L

    const val CLOSE_AUTH_REQUIRED = 4401
    const val CLOSE_AUTH_FAILED = 4403
    const val CLOSE_REPLACED = 4409
}

data class DeviceInfo(
    val name: String,
    val manufacturer: String,
    val model: String,
    val android: String,
    val sdk: Int,
    val appVersion: String,
) {
    fun toJson(): JSONObject = JSONObject().apply {
        put("name", name)
        put("manufacturer", manufacturer)
        put("model", model)
        put("android", android)
        put("sdk", sdk)
        put("appVersion", appVersion)
    }
}

data class PermissionsStatus(
    val notifications: Boolean,
    val accessibility: Boolean,
    val batteryUnrestricted: Boolean,
    val media: Boolean,
    val postNotifications: Boolean,
    val overlay: Boolean,
    val writeSecureSettings: Boolean,
) {
    fun toJson(): JSONObject = JSONObject().apply {
        put("notifications", notifications)
        put("accessibility", accessibility)
        put("batteryUnrestricted", batteryUnrestricted)
        put("media", media)
        put("postNotifications", postNotifications)
        put("overlay", overlay)
        put("writeSecureSettings", writeSecureSettings)
    }
}

data class ScreenStatus(
    val state: String, // idle | awaiting_consent | streaming | denied | error
    val width: Int,
    val height: Int,
) {
    fun toJson(): JSONObject = JSONObject().apply {
        put("state", state)
        put("width", width)
        put("height", height)
    }
}

data class AdbStatus(
    val wifiEnabled: Boolean,
    val ip: String,
    val port: Int,
) {
    fun toJson(): JSONObject = JSONObject().apply {
        put("wifiEnabled", wifiEnabled)
        put("ip", ip)
        put("port", port)
    }
}

data class NotificationActionDto(
    val index: Int,
    val title: String,
    val reply: Boolean,
) {
    fun toJson(): JSONObject = JSONObject().apply {
        put("i", index)
        put("title", title)
        put("reply", reply)
    }
}

data class NotificationItemDto(
    val key: String,
    val pkg: String,
    val app: String,
    val title: String,
    val text: String,
    val time: Long,
    val actions: List<NotificationActionDto>,
    val iconBase64: String? = null,
) {
    fun toJson(includeType: Boolean): JSONObject = JSONObject().apply {
        if (includeType) put("type", "notif")
        put("key", key)
        put("pkg", pkg)
        put("app", app)
        put("title", title)
        put("text", text)
        put("time", time)
        put("actions", JSONArray().apply {
            actions.forEach { put(it.toJson()) }
        })
        if (!iconBase64.isNullOrEmpty()) {
            put("icon", iconBase64)
        }
    }
}

data class MediaFileItem(
    val itemId: Long,
    val name: String,
    val size: Long,
    val modified: Long,
    val mime: String,
) {
    fun toJson(): JSONObject = JSONObject().apply {
        put("itemId", itemId)
        put("name", name)
        put("size", size)
        put("modified", modified)
        put("mime", mime)
    }
}

data class AppEntry(
    val pkg: String,
    val label: String,
) {
    fun toJson(): JSONObject = JSONObject().apply {
        put("pkg", pkg)
        put("label", label)
    }
}

sealed class IncomingMessage {
    data class Paired(
        val deviceId: String,
        val deviceKey: String,
        val pcId: String,
        val pcName: String,
    ) : IncomingMessage()

    data class Welcome(
        val pcId: String,
        val pcName: String,
    ) : IncomingMessage()

    data class Error(
        val code: String,
        val message: String,
    ) : IncomingMessage()

    data class Pong(val t: Long) : IncomingMessage()

    data class NotifReply(val key: String, val action: Int, val text: String) : IncomingMessage()
    data class NotifAction(val key: String, val action: Int) : IncomingMessage()
    data class NotifDismiss(val key: String) : IncomingMessage()

    data class ScreenStart(val maxSize: Int, val fps: Int, val quality: Int) : IncomingMessage()
    data object ScreenStop : IncomingMessage()
    data class ScreenConfig(val maxSize: Int, val fps: Int, val quality: Int) : IncomingMessage()

    data class Tap(val x: Float, val y: Float) : IncomingMessage()
    data class LongPress(val x: Float, val y: Float, val ms: Long) : IncomingMessage()
    data class Swipe(val x1: Float, val y1: Float, val x2: Float, val y2: Float, val ms: Long) : IncomingMessage()
    data class Scroll(val x: Float, val y: Float, val dy: Float) : IncomingMessage()
    data class Key(val key: String) : IncomingMessage()
    data class TextAppend(val text: String) : IncomingMessage()
    data class TextSet(val text: String) : IncomingMessage()
    data object Backspace : IncomingMessage()
    data object Enter : IncomingMessage()

    data class FilesList(val id: String, val root: String, val offset: Int, val limit: Int) : IncomingMessage()
    data class ThumbGet(val id: String, val root: String, val itemId: Long) : IncomingMessage()
    data class FileGet(val id: String, val root: String, val itemId: Long) : IncomingMessage()
    data class FilePutBegin(val id: String, val name: String, val size: Long, val mime: String) : IncomingMessage()
    data class FilePutEnd(val id: String, val sha256: String) : IncomingMessage()

    data class AppsList(val id: String) : IncomingMessage()
    data object AdbEnable : IncomingMessage()
    data object Ring : IncomingMessage()
    data class OpenUrl(val url: String) : IncomingMessage()
    data class MediaKey(val action: String) : IncomingMessage()
    data class Unknown(val type: String) : IncomingMessage()
}

object ProtocolCodec {

    fun encodePair(token: String, device: DeviceInfo): String = JSONObject().apply {
        put("type", "pair")
        put("token", token)
        put("device", device.toJson())
    }.toString()

    fun encodeHello(deviceId: String, deviceKey: String, device: DeviceInfo): String = JSONObject().apply {
        put("type", "hello")
        put("deviceId", deviceId)
        put("deviceKey", deviceKey)
        put("device", device.toJson())
    }.toString()

    fun encodePing(t: Long): String = JSONObject().apply {
        put("type", "ping")
        put("t", t)
    }.toString()

    fun encodeUnpair(): String = JSONObject().apply {
        put("type", "unpair")
    }.toString()

    fun encodeStatus(
        battery: Int,
        charging: Boolean,
        network: String,
        permissions: PermissionsStatus,
        screen: ScreenStatus,
        adb: AdbStatus,
    ): String = JSONObject().apply {
        put("type", "status")
        put("battery", battery)
        put("charging", charging)
        put("network", network)
        put("permissions", permissions.toJson())
        put("screen", screen.toJson())
        put("adb", adb.toJson())
    }.toString()

    fun encodeNotif(item: NotificationItemDto): String = item.toJson(includeType = true).toString()

    fun encodeNotifRemoved(key: String): String = JSONObject().apply {
        put("type", "notif_removed")
        put("key", key)
    }.toString()

    fun encodeNotifSnapshot(items: List<NotificationItemDto>): String = JSONObject().apply {
        put("type", "notif_snapshot")
        put("items", JSONArray().apply {
            items.forEach { put(it.toJson(includeType = false)) }
        })
    }.toString()

    fun encodeNotifResult(key: String, ok: Boolean, error: String? = null): String = JSONObject().apply {
        put("type", "notif_result")
        put("key", key)
        put("ok", ok)
        put("error", error ?: JSONObject.NULL)
    }.toString()

    fun encodeInputUnavailable(reason: String = "accessibility_disabled"): String = JSONObject().apply {
        put("type", "input_unavailable")
        put("reason", reason)
    }.toString()

    fun encodeFilesResult(id: String, root: String, total: Int, items: List<MediaFileItem>): String =
        JSONObject().apply {
            put("type", "files_result")
            put("id", id)
            put("root", root)
            put("total", total)
            put("items", JSONArray().apply {
                items.forEach { put(it.toJson()) }
            })
        }.toString()

    fun encodeFileBegin(id: String, name: String, size: Long): String = JSONObject().apply {
        put("type", "file_begin")
        put("id", id)
        put("name", name)
        put("size", size)
    }.toString()

    fun encodeFileEnd(id: String, sha256: String): String = JSONObject().apply {
        put("type", "file_end")
        put("id", id)
        put("sha256", sha256)
    }.toString()

    fun encodeFilePutResult(id: String, ok: Boolean, error: String? = null): String = JSONObject().apply {
        put("type", "file_put_result")
        put("id", id)
        put("ok", ok)
        put("error", error ?: JSONObject.NULL)
    }.toString()

    fun encodeFileError(id: String, error: String): String = JSONObject().apply {
        put("type", "file_error")
        put("id", id)
        put("error", error)
    }.toString()

    fun encodeAppsResult(id: String, items: List<AppEntry>): String = JSONObject().apply {
        put("type", "apps_result")
        put("id", id)
        put("items", JSONArray().apply {
            items.forEach { put(it.toJson()) }
        })
    }.toString()

    fun decode(raw: String): IncomingMessage? {
        val obj = try {
            JSONObject(raw)
        } catch (_: Exception) {
            return null
        }
        val type = obj.optString("type", "")
        if (type.isEmpty()) return null

        return when (type) {
            "paired" -> IncomingMessage.Paired(
                deviceId = obj.optString("deviceId", ""),
                deviceKey = obj.optString("deviceKey", ""),
                pcId = obj.optString("pcId", ""),
                pcName = obj.optString("pcName", ""),
            )
            "welcome" -> IncomingMessage.Welcome(
                pcId = obj.optString("pcId", ""),
                pcName = obj.optString("pcName", ""),
            )
            "error" -> IncomingMessage.Error(
                code = obj.optString("code", ""),
                message = obj.optString("message", ""),
            )
            "pong" -> IncomingMessage.Pong(t = obj.optLong("t", 0L))
            "notif_reply" -> IncomingMessage.NotifReply(
                key = obj.optString("key", ""),
                action = obj.optInt("action", 0),
                text = obj.optString("text", ""),
            )
            "notif_action" -> IncomingMessage.NotifAction(
                key = obj.optString("key", ""),
                action = obj.optInt("action", 0),
            )
            "notif_dismiss" -> IncomingMessage.NotifDismiss(key = obj.optString("key", ""))
            "screen_start" -> IncomingMessage.ScreenStart(
                maxSize = obj.optInt("maxSize", 1280).coerceIn(240, 4096),
                fps = obj.optInt("fps", 12).coerceIn(1, 60),
                quality = obj.optInt("quality", 60).coerceIn(10, 100),
            )
            "screen_stop" -> IncomingMessage.ScreenStop
            "screen_config" -> IncomingMessage.ScreenConfig(
                maxSize = obj.optInt("maxSize", 1280).coerceIn(240, 4096),
                fps = obj.optInt("fps", 12).coerceIn(1, 60),
                quality = obj.optInt("quality", 60).coerceIn(10, 100),
            )
            "tap" -> IncomingMessage.Tap(
                x = obj.optDouble("x", 0.0).toFloat(),
                y = obj.optDouble("y", 0.0).toFloat(),
            )
            "longpress" -> IncomingMessage.LongPress(
                x = obj.optDouble("x", 0.0).toFloat(),
                y = obj.optDouble("y", 0.0).toFloat(),
                ms = obj.optLong("ms", 600L).coerceIn(100L, 5000L),
            )
            "swipe" -> IncomingMessage.Swipe(
                x1 = obj.optDouble("x1", 0.0).toFloat(),
                y1 = obj.optDouble("y1", 0.0).toFloat(),
                x2 = obj.optDouble("x2", 0.0).toFloat(),
                y2 = obj.optDouble("y2", 0.0).toFloat(),
                ms = obj.optLong("ms", 250L).coerceIn(50L, 5000L),
            )
            "scroll" -> IncomingMessage.Scroll(
                x = obj.optDouble("x", 0.5).toFloat(),
                y = obj.optDouble("y", 0.5).toFloat(),
                dy = obj.optDouble("dy", 0.0).toFloat(),
            )
            "key" -> IncomingMessage.Key(key = obj.optString("key", ""))
            "text" -> IncomingMessage.TextAppend(text = obj.optString("text", ""))
            "text_set" -> IncomingMessage.TextSet(text = obj.optString("text", ""))
            "backspace" -> IncomingMessage.Backspace
            "enter" -> IncomingMessage.Enter
            "files_list" -> IncomingMessage.FilesList(
                id = obj.optString("id", ""),
                root = obj.optString("root", "images"),
                offset = obj.optInt("offset", 0).coerceAtLeast(0),
                limit = obj.optInt("limit", 100).coerceIn(1, 500),
            )
            "thumb_get" -> IncomingMessage.ThumbGet(
                id = obj.optString("id", ""),
                root = obj.optString("root", "images"),
                itemId = obj.optLong("itemId", -1L),
            )
            "file_get" -> IncomingMessage.FileGet(
                id = obj.optString("id", ""),
                root = obj.optString("root", "images"),
                itemId = obj.optLong("itemId", -1L),
            )
            "file_put_begin" -> IncomingMessage.FilePutBegin(
                id = obj.optString("id", ""),
                name = obj.optString("name", "file.bin"),
                size = obj.optLong("size", 0L),
                mime = obj.optString("mime", "application/octet-stream"),
            )
            "file_put_end" -> IncomingMessage.FilePutEnd(
                id = obj.optString("id", ""),
                sha256 = obj.optString("sha256", ""),
            )
            "apps_list" -> IncomingMessage.AppsList(id = obj.optString("id", ""))
            "adb_enable" -> IncomingMessage.AdbEnable
            "ring" -> IncomingMessage.Ring
            "open_url" -> IncomingMessage.OpenUrl(url = obj.optString("url", ""))
            "media_key" -> IncomingMessage.MediaKey(action = obj.optString("action", ""))
            else -> IncomingMessage.Unknown(type)
        }
    }
}
