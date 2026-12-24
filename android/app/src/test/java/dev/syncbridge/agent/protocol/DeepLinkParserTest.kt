package dev.syncbridge.agent.protocol

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Test

class DeepLinkParserTest {

    private val validFp = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"

    @Test
    fun parsesSyncbridgeScheme() {
        val url = "syncbridge://pair?t=abc123token&fp=$validFp&h=192.168.1.10%3A47801%2C100.64.0.1%3A47801&n=My%20PC"
        val req = DeepLinkParser.parse(url)
        assertNotNull(req)
        assertEquals("abc123token", req!!.token)
        assertEquals(validFp, req.fingerprint)
        assertEquals(listOf("192.168.1.10:47801", "100.64.0.1:47801"), req.hosts)
        assertEquals("My PC", req.pcName)
    }

    @Test
    fun parsesIntentSchemeWithFragment() {
        val url = "intent://pair?t=tok42&fp=${validFp.uppercase()}&h=10.0.0.2:47801&n=DESKTOP-1#Intent;scheme=syncbridge;package=dev.syncbridge.agent;end"
        val req = DeepLinkParser.parse(url)
        assertNotNull(req)
        assertEquals("tok42", req!!.token)
        assertEquals(validFp, req.fingerprint)
        assertEquals(listOf("10.0.0.2:47801"), req.hosts)
        assertEquals("DESKTOP-1", req.pcName)
    }

    @Test
    fun rejectsBadFingerprintOrMissingToken() {
        assertNull(DeepLinkParser.parse("syncbridge://pair?t=abc&fp=short&h=1.2.3.4:47801&n=PC"))
        assertNull(DeepLinkParser.parse("syncbridge://pair?t=&fp=$validFp&h=1.2.3.4:47801&n=PC"))
        assertNull(DeepLinkParser.parse("syncbridge://pair?t=abc&fp=$validFp&h=&n=PC"))
        assertNull(DeepLinkParser.parse("https://pair?t=abc&fp=$validFp&h=1.2.3.4:47801&n=PC"))
    }
}
