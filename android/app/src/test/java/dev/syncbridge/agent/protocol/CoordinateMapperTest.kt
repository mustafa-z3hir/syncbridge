package dev.syncbridge.agent.protocol

import org.junit.Assert.assertEquals
import org.junit.Test

class CoordinateMapperTest {

    @Test
    fun mapsNormalizedCornersAndCenter() {
        val topLeft = CoordinateMapper.mapNormalized(0f, 0f, 1080, 2400)
        assertEquals(0f, topLeft.x, 0.01f)
        assertEquals(0f, topLeft.y, 0.01f)

        val bottomRight = CoordinateMapper.mapNormalized(1f, 1f, 1080, 2400)
        assertEquals(1079f, bottomRight.x, 0.01f)
        assertEquals(2399f, bottomRight.y, 0.01f)

        val clamped = CoordinateMapper.mapNormalized(1.5f, -0.2f, 1000, 2000)
        assertEquals(999f, clamped.x, 0.01f)
        assertEquals(0f, clamped.y, 0.01f)
    }
}
