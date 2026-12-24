package dev.syncbridge.agent.protocol

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Test

class BinaryFramesTest {

    @Test
    fun encodesScreenFrameWithKindPrefix() {
        val jpeg = byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0x01, 0x02)
        val frame = BinaryFrames.encodeScreenFrame(jpeg)
        assertEquals(BinaryFrameKinds.SCREEN_FRAME, frame[0])
        assertArrayEquals(jpeg, frame.copyOfRange(1, frame.size))
    }

    @Test
    fun roundTripsIdPayloadFrame() {
        val payload = "hello-chunk".toByteArray(Charsets.UTF_8)
        val frame = BinaryFrames.encodeIdPayload(BinaryFrameKinds.FILE_DOWNLOAD_CHUNK, "dl-42", payload)
        val decoded = BinaryFrames.decodeIdPayload(frame)
        assertNotNull(decoded)
        assertEquals(BinaryFrameKinds.FILE_DOWNLOAD_CHUNK, decoded!!.kind)
        assertEquals("dl-42", decoded.id)
        assertArrayEquals(payload, decoded.payload)
    }

    @Test
    fun rejectsMalformedIdPayloadFrames() {
        assertNull(BinaryFrames.decodeIdPayload(byteArrayOf()))
        assertNull(BinaryFrames.decodeIdPayload(byteArrayOf(0x02, 0x05, 0x41)))
        assertNull(BinaryFrames.decodeIdPayload(byteArrayOf(0x02, 0x00)))
    }
}
