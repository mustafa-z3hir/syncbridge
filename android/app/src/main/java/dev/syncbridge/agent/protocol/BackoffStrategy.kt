package dev.syncbridge.agent.protocol

import kotlin.math.roundToLong

class BackoffStrategy(
    private val stepsSeconds: List<Long> = listOf(1, 2, 4, 8, 16, 30, 60),
    private val jitterFraction: Double = 0.20,
    private val randomUnit: () -> Double = { Math.random() }, // [0.0, 1.0)
) {
    private var attempt = 0

    fun nextDelayMs(): Long {
        val idx = attempt.coerceAtMost(stepsSeconds.lastIndex)
        val baseMs = stepsSeconds[idx] * 1000L
        attempt++
        val factor = 1.0 + ((randomUnit() * 2.0) - 1.0) * jitterFraction
        return (baseMs * factor).roundToLong().coerceAtLeast(100L)
    }

    fun reset() {
        attempt = 0
    }

    fun currentAttempt(): Int = attempt
}
