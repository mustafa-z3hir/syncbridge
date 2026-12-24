package dev.syncbridge.agent.protocol

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test

class ProtocolCodecTest {

    @Test
    fun encodesStatusAndPairMessages() {
        val device = DeviceInfo("Phone", "Google", "Pixel", "15", 35, "0.1.0")
        val pairJson = JSONObject(ProtocolCodec.encodePair("tok123", device))
        assertEquals("pair", pairJson.getString("type"))
        assertEquals("tok123", pairJson.getString("token"))
        assertEquals(35, pairJson.getJSONObject("device").getInt("sdk"))

        val statusJson = JSONObject(
            ProtocolCodec.encodeStatus(
                battery = 87,
                charging = true,
                network = "wifi",
                permissions = PermissionsStatus(true, false, true, true, true, false, false),
                screen = ScreenStatus("idle", 0, 0),
                adb = AdbStatus(false, "192.168.1.20", 0),
            )
        )
        assertEquals("status", statusJson.getString("type"))
        assertEquals(87, statusJson.getInt("battery"))
        assertTrue(statusJson.getJSONObject("permissions").getBoolean("notifications"))
        assertEquals("idle", statusJson.getJSONObject("screen").getString("state"))
    }

    @Test
    fun decodesKnownAndUnknownMessagesSafely() {
        val welcome = ProtocolCodec.decode("""{"type":"welcome","pcId":"p1","pcName":"PC","extra":123}""")
        assertEquals(IncomingMessage.Welcome("p1", "PC"), welcome)

        val tap = ProtocolCodec.decode("""{"type":"tap","x":0.5,"y":0.25}""") as IncomingMessage.Tap
        assertEquals(0.5f, tap.x, 0.0001f)
        assertEquals(0.25f, tap.y, 0.0001f)

        val filesList = ProtocolCodec.decode("""{"type":"files_list","id":"r1","root":"images","offset":10,"limit":50}""")
        assertNotNull(filesList)
        assertEquals(IncomingMessage.FilesList("r1", "images", 10, 50), filesList)

        val unknown = ProtocolCodec.decode("""{"type":"future_msg","foo":"bar"}""")
        assertEquals(IncomingMessage.Unknown("future_msg"), unknown)
    }
}
