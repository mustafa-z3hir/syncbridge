package dev.syncbridge.agent.crypto

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class PinMatcherTest {

    @Test
    fun matchesExactAndCaseInsensitiveSha256() {
        val der = "sample-certificate-der-bytes".toByteArray(Charsets.UTF_8)
        val hex = PinMatcher.sha256Hex(der)
        assertEquals(64, hex.length)
        assertTrue(PinMatcher.matches(der, hex))
        assertTrue(PinMatcher.matches(der, hex.uppercase()))
    }

    @Test
    fun rejectsMismatchOrInvalidLength() {
        val der = "sample-certificate-der-bytes".toByteArray(Charsets.UTF_8)
        val hex = PinMatcher.sha256Hex(der)
        val flipped = (if (hex[0] == 'a') 'b' else 'a') + hex.substring(1)
        assertFalse(PinMatcher.matches(der, flipped))
        assertFalse(PinMatcher.matches(der, "abcd"))
    }
}
