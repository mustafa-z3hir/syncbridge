package dev.syncbridge.agent.protocol

import java.nio.charset.StandardCharsets

object BinaryFrameKinds {
    const val SCREEN_FRAME: Byte = 0x01
    const val FILE_DOWNLOAD_CHUNK: Byte = 0x02
    const val FILE_UPLOAD_CHUNK: Byte = 0x03
    const val THUMBNAIL: Byte = 0x04
}

data class IdPayloadFrame(
    val kind: Byte,
    val id: String,
    val payload: ByteArray,
)

object BinaryFrames {

    fun encodeScreenFrame(jpegBytes: ByteArray): ByteArray {
        val out = ByteArray(1 + jpegBytes.size)
        out[0] = BinaryFrameKinds.SCREEN_FRAME
        System.arraycopy(jpegBytes, 0, out, 1, jpegBytes.size)
        return out
    }

    fun encodeIdPayload(kind: Byte, id: String, payload: ByteArray, payloadLen: Int = payload.size): ByteArray {
        val idBytes = id.toByteArray(StandardCharsets.US_ASCII)
        require(idBytes.size in 1..255) { "id length must be 1..255 ASCII bytes, got ${idBytes.size}" }
        require(payloadLen in 0..payload.size) { "invalid payloadLen $payloadLen" }
        val out = ByteArray(2 + idBytes.size + payloadLen)
        out[0] = kind
        out[1] = idBytes.size.toByte()
        System.arraycopy(idBytes, 0, out, 2, idBytes.size)
        System.arraycopy(payload, 0, out, 2 + idBytes.size, payloadLen)
        return out
    }

    fun decodeIdPayload(frame: ByteArray): IdPayloadFrame? {
        if (frame.size < 2) return null
        val kind = frame[0]
        val idLen = frame[1].toInt() and 0xFF
        if (idLen == 0 || frame.size < 2 + idLen) return null
        val id = String(frame, 2, idLen, StandardCharsets.US_ASCII)
        val payload = frame.copyOfRange(2 + idLen, frame.size)
        return IdPayloadFrame(kind = kind, id = id, payload = payload)
    }
}
