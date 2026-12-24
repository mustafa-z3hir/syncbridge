package dev.syncbridge.agent.protocol

import java.net.URI
import java.net.URLDecoder
import java.nio.charset.StandardCharsets

data class PairingRequest(
    val token: String,
    val fingerprint: String,
    val hosts: List<String>,
    val pcName: String,
)

object DeepLinkParser {

    private val hex64Regex = Regex("^[0-9a-f]{64}$")

    fun parse(rawUri: String?): PairingRequest? {
        if (rawUri.isNullOrBlank()) return null
        val cleaned = rawUri.trim().substringBefore("#Intent;")
        val uri = try {
            URI(cleaned)
        } catch (_: Exception) {
            return null
        }

        val scheme = uri.scheme?.lowercase() ?: return null
        if (scheme != "syncbridge" && scheme != "intent") return null
        if (uri.host?.lowercase() != "pair") return null

        val query = uri.rawQuery ?: return null
        val params = parseQueryParams(query)

        val token = params["t"]?.trim().orEmpty()
        val fp = params["fp"]?.trim()?.lowercase().orEmpty()
        val hostsRaw = params["h"]?.trim().orEmpty()
        val pcName = params["n"]?.trim().orEmpty().ifEmpty { "SyncBridge PC" }

        if (token.isEmpty()) return null
        if (!hex64Regex.matches(fp)) return null

        val hosts = hostsRaw.split(',')
            .map { it.trim() }
            .filter { it.isNotEmpty() && isValidHostPort(it) }
        if (hosts.isEmpty()) return null

        return PairingRequest(
            token = token,
            fingerprint = fp,
            hosts = hosts,
            pcName = pcName,
        )
    }

    private fun parseQueryParams(rawQuery: String): Map<String, String> {
        val result = mutableMapOf<String, String>()
        for (pair in rawQuery.split('&')) {
            if (pair.isEmpty()) continue
            val idx = pair.indexOf('=')
            val key = if (idx >= 0) pair.substring(0, idx) else pair
            val value = if (idx >= 0) pair.substring(idx + 1) else ""
            val decodedKey = URLDecoder.decode(key, StandardCharsets.UTF_8)
            val decodedValue = URLDecoder.decode(value, StandardCharsets.UTF_8)
            result[decodedKey] = decodedValue
        }
        return result
    }

    private fun isValidHostPort(value: String): Boolean {
        if (value.contains('/') || value.contains(' ')) return false
        val colonIdx = value.lastIndexOf(':')
        if (colonIdx <= 0 || colonIdx == value.lastIndex) return true // allow bare host too
        val portStr = value.substring(colonIdx + 1)
        val port = portStr.toIntOrNull() ?: return false
        return port in 1..65535
    }
}
