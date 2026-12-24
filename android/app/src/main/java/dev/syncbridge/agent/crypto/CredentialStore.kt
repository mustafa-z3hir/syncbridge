package dev.syncbridge.agent.crypto

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import org.json.JSONArray
import org.json.JSONObject
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

data class PairedPc(
    val deviceId: String,
    val deviceKey: String,
    val fingerprint: String,
    val hosts: List<String>,
    val lastGoodHost: String?,
    val pcId: String,
    val pcName: String,
) {
    fun orderedHosts(): List<String> {
        val last = lastGoodHost?.takeIf { it.isNotBlank() && hosts.contains(it) }
        return if (last != null) {
            listOf(last) + hosts.filter { it != last }
        } else {
            hosts
        }
    }
}

class CredentialStore(context: Context) {

    private val appContext = context.applicationContext
    private val prefs = appContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)

    @Synchronized
    fun getPairedPcs(): List<PairedPc> {
        val blob = prefs.getString(KEY_PAIRED_PCS_ENC, null) ?: return emptyList()
        val plaintext = decrypt(blob) ?: return emptyList()
        return parseList(plaintext)
    }

    @Synchronized
    fun upsertPairedPc(pc: PairedPc) {
        val current = getPairedPcs().toMutableList()
        val idx = current.indexOfFirst {
            (pc.pcId.isNotEmpty() && it.pcId == pc.pcId) || it.deviceId == pc.deviceId
        }
        if (idx >= 0) {
            current[idx] = pc
        } else {
            current.add(pc)
        }
        saveList(current)
    }

    @Synchronized
    fun updateLastGoodHost(deviceId: String, host: String) {
        val current = getPairedPcs().toMutableList()
        val idx = current.indexOfFirst { it.deviceId == deviceId }
        if (idx >= 0 && current[idx].lastGoodHost != host) {
            current[idx] = current[idx].copy(lastGoodHost = host)
            saveList(current)
        }
    }

    @Synchronized
    fun removePairedPc(deviceId: String) {
        val current = getPairedPcs().filterNot { it.deviceId == deviceId }
        saveList(current)
    }

    fun isAutoEnableAdbWifi(): Boolean = prefs.getBoolean(KEY_AUTO_ADB_WIFI, false)

    fun setAutoEnableAdbWifi(enabled: Boolean) {
        prefs.edit().putBoolean(KEY_AUTO_ADB_WIFI, enabled).apply()
    }

    private fun saveList(list: List<PairedPc>) {
        val arr = JSONArray()
        for (pc in list) {
            arr.put(JSONObject().apply {
                put("deviceId", pc.deviceId)
                put("deviceKey", pc.deviceKey)
                put("fingerprint", pc.fingerprint)
                put("hosts", JSONArray(pc.hosts))
                put("lastGoodHost", pc.lastGoodHost ?: JSONObject.NULL)
                put("pcId", pc.pcId)
                put("pcName", pc.pcName)
            })
        }
        val encrypted = encrypt(arr.toString())
        prefs.edit().putString(KEY_PAIRED_PCS_ENC, encrypted).apply()
    }

    private fun parseList(json: String): List<PairedPc> {
        val arr = try {
            JSONArray(json)
        } catch (_: Exception) {
            return emptyList()
        }
        val out = mutableListOf<PairedPc>()
        for (i in 0 until arr.length()) {
            val obj = arr.optJSONObject(i) ?: continue
            val hostsArr = obj.optJSONArray("hosts") ?: JSONArray()
            val hosts = (0 until hostsArr.length()).mapNotNull { idx ->
                hostsArr.optString(idx, "").takeIf { it.isNotBlank() }
            }
            val deviceId = obj.optString("deviceId", "")
            val deviceKey = obj.optString("deviceKey", "")
            val fp = obj.optString("fingerprint", "")
            if (deviceId.isBlank() || deviceKey.isBlank() || fp.isBlank() || hosts.isEmpty()) continue
            out.add(
                PairedPc(
                    deviceId = deviceId,
                    deviceKey = deviceKey,
                    fingerprint = fp,
                    hosts = hosts,
                    lastGoodHost = obj.optString("lastGoodHost", "").takeIf { it.isNotBlank() && it != "null" },
                    pcId = obj.optString("pcId", ""),
                    pcName = obj.optString("pcName", "SyncBridge PC"),
                )
            )
        }
        return out
    }

    private fun getOrCreateKey(): SecretKey {
        val ks = KeyStore.getInstance(ANDROID_KEYSTORE).apply { load(null) }
        val existing = ks.getKey(KEY_ALIAS, null) as? SecretKey
        if (existing != null) return existing

        val generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, ANDROID_KEYSTORE)
        val spec = KeyGenParameterSpec.Builder(
            KEY_ALIAS,
            KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT,
        )
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
            .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
            .setKeySize(256)
            .build()
        generator.init(spec)
        return generator.generateKey()
    }

    private fun encrypt(plaintext: String): String {
        val cipher = Cipher.getInstance(TRANSFORMATION)
        cipher.init(Cipher.ENCRYPT_MODE, getOrCreateKey())
        val iv = cipher.iv
        val ciphertext = cipher.doFinal(plaintext.toByteArray(Charsets.UTF_8))
        val combined = ByteArray(1 + iv.size + ciphertext.size)
        combined[0] = iv.size.toByte()
        System.arraycopy(iv, 0, combined, 1, iv.size)
        System.arraycopy(ciphertext, 0, combined, 1 + iv.size, ciphertext.size)
        return Base64.encodeToString(combined, Base64.NO_WRAP)
    }

    private fun decrypt(encoded: String): String? {
        return try {
            val combined = Base64.decode(encoded, Base64.NO_WRAP)
            if (combined.size < 2) return null
            val ivLen = combined[0].toInt() and 0xFF
            if (combined.size < 1 + ivLen) return null
            val iv = combined.copyOfRange(1, 1 + ivLen)
            val ciphertext = combined.copyOfRange(1 + ivLen, combined.size)
            val cipher = Cipher.getInstance(TRANSFORMATION)
            cipher.init(Cipher.DECRYPT_MODE, getOrCreateKey(), GCMParameterSpec(128, iv))
            String(cipher.doFinal(ciphertext), Charsets.UTF_8)
        } catch (_: Exception) {
            null
        }
    }

    companion object {
        private const val ANDROID_KEYSTORE = "AndroidKeyStore"
        private const val KEY_ALIAS = "SyncBridgeCredsKey"
        private const val TRANSFORMATION = "AES/GCM/NoPadding"
        private const val PREFS_NAME = "syncbridge_creds"
        private const val KEY_PAIRED_PCS_ENC = "paired_pcs_enc"
        private const val KEY_AUTO_ADB_WIFI = "auto_adb_wifi"
    }
}
