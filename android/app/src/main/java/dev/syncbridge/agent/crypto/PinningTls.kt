package dev.syncbridge.agent.crypto

import java.security.MessageDigest
import java.security.SecureRandom
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import javax.net.ssl.HostnameVerifier
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSession
import javax.net.ssl.SSLSocketFactory
import javax.net.ssl.TrustManager
import javax.net.ssl.X509TrustManager

object PinMatcher {
    fun sha256Hex(derBytes: ByteArray): String {
        val digest = MessageDigest.getInstance("SHA-256").digest(derBytes)
        return buildString(digest.size * 2) {
            for (b in digest) {
                val v = b.toInt() and 0xFF
                append(Character.forDigit(v ushr 4, 16))
                append(Character.forDigit(v and 0x0F, 16))
            }
        }
    }

    fun matches(derBytes: ByteArray, expectedHex: String): Boolean {
        val normalized = expectedHex.trim().lowercase()
        if (normalized.length != 64) return false
        val actual = sha256Hex(derBytes)
        return MessageDigest.isEqual(
            actual.toByteArray(Charsets.US_ASCII),
            normalized.toByteArray(Charsets.US_ASCII),
        )
    }
}

class PinnedCertificateTrustManager(
    private val expectedFingerprintHex: String,
) : X509TrustManager {

    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) {
        throw CertificateException("Client certificates are not supported")
    }

    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
        if (chain.isNullOrEmpty()) {
            throw CertificateException("Empty server certificate chain")
        }
        val leaf = chain[0]
        if (!PinMatcher.matches(leaf.encoded, expectedFingerprintHex)) {
            val actual = PinMatcher.sha256Hex(leaf.encoded)
            throw CertificateException("Certificate pin mismatch: expected=$expectedFingerprintHex actual=$actual")
        }
    }

    override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
}

class PinnedHostnameVerifier(
    private val expectedFingerprintHex: String,
) : HostnameVerifier {
    override fun verify(hostname: String?, session: SSLSession?): Boolean {
        val certs = try {
            session?.peerCertificates
        } catch (_: Exception) {
            null
        } ?: return false
        if (certs.isEmpty()) return false
        return PinMatcher.matches(certs[0].encoded, expectedFingerprintHex)
    }
}

data class PinnedTlsConfig(
    val sslSocketFactory: SSLSocketFactory,
    val trustManager: X509TrustManager,
    val hostnameVerifier: HostnameVerifier,
)

object PinningTlsFactory {
    fun create(expectedFingerprintHex: String): PinnedTlsConfig {
        val tm = PinnedCertificateTrustManager(expectedFingerprintHex)
        val sslContext = SSLContext.getInstance("TLS")
        sslContext.init(null, arrayOf<TrustManager>(tm), SecureRandom())
        return PinnedTlsConfig(
            sslSocketFactory = sslContext.socketFactory,
            trustManager = tm,
            hostnameVerifier = PinnedHostnameVerifier(expectedFingerprintHex),
        )
    }
}
