package ru.pariskommune.admin.data

import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import org.json.JSONObject
import java.nio.ByteBuffer
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec
import android.content.Context

/** Small encrypted-at-rest store. AES key is non-exportable in Android Keystore. */
class SecureTicketStore(context: Context) {
    private val prefs = context.getSharedPreferences("paired_hosts_secure", Context.MODE_PRIVATE)
    private val alias = "paris_commune_mobile_pairing_v1"

    fun save(ticket: PairingTicket) {
        val plain = JSONObject().put("deviceId", ticket.deviceId).put("displayName", ticket.displayName)
            .put("hostName", ticket.hostName).put("lanEndpoint", ticket.lanEndpoint)
            .put("relayEndpoint", ticket.relayEndpoint).put("certificateSha256", ticket.certificateSha256)
            .put("expiresAt", ticket.expiresAt.toString()).toString().toByteArray(Charsets.UTF_8)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, key())
        val encrypted = cipher.doFinal(plain)
        val packed = ByteBuffer.allocate(1 + cipher.iv.size + encrypted.size).put(cipher.iv.size.toByte()).put(cipher.iv).put(encrypted).array()
        prefs.edit().putString(ticket.deviceId, Base64.encodeToString(packed, Base64.NO_WRAP)).apply()
    }

    private fun key(): SecretKey {
        val ks = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (ks.getKey(alias, null) as? SecretKey)?.let { return it }
        val gen = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
        gen.init(KeyGenParameterSpec.Builder(alias, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
            .setRandomizedEncryptionRequired(true).build())
        return gen.generateKey()
    }
}
