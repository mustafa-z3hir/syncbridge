package dev.syncbridge.agent.protocol

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class BackoffStrategyTest {

    @Test
    fun followsExpectedProgressionAndCap() {
        // randomUnit = 0.5 => jitter factor = 1.0 (exact base delay)
        val backoff = BackoffStrategy(randomUnit = { 0.5 })
        val delays = (1..9).map { backoff.nextDelayMs() }
        assertEquals(
            listOf(1000L, 2000L, 4000L, 8000L, 16000L, 30000L, 60000L, 60000L, 60000L),
            delays,
        )
        backoff.reset()
        assertEquals(1000L, backoff.nextDelayMs())
    }

    @Test
    fun appliesPlusMinusTwentyPercentJitter() {
        val minBackoff = BackoffStrategy(randomUnit = { 0.0 })
        val maxBackoff = BackoffStrategy(randomUnit = { 1.0 })
        assertEquals(800L, minBackoff.nextDelayMs())
        assertEquals(1200L, maxBackoff.nextDelayMs())
        assertTrue(minBackoff.nextDelayMs() in 1600L..2400L)
    }
}
