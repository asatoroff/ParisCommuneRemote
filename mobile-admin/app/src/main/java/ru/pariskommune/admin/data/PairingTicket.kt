package ru.pariskommune.admin.data

import org.json.JSONObject
import java.time.Instant

/** QR payload emitted by an explicitly enabled Windows Host pairing screen. */
data class PairingTicket(
    val version: Int, val deviceId: String, val displayName: String, val hostName: String,
    val lanEndpoint: String, val relayEndpoint: String?, val certificateSha256: String,
    val nonce: String, val expiresAt: Instant
) {
    fun validate(now: Instant = Instant.now()): String? {
        if (version != 1) return "Неподдерживаемая версия билета"
        if (deviceId.isBlank() || deviceId.length > 128 || displayName.isBlank()) return "Некорректное устройство"
        if (!certificateSha256.matches(Regex("[A-Fa-f0-9]{64}"))) return "Отпечаток сертификата должен быть SHA-256"
        if (nonce.length < 32) return "Некорректный одноразовый код"
        if (!lanEndpoint.startsWith("tls://") && !lanEndpoint.startsWith("https://")) return "Разрешены только TLS/HTTPS адреса"
        if (!expiresAt.isAfter(now) || expiresAt.isAfter(now.plusSeconds(600))) return "Билет истёк или срок действия превышает 10 минут"
        return null
    }

    companion object {
        fun parse(json: String): PairingTicket {
            require(json.length <= 8192) { "Билет слишком большой" }
            val j = JSONObject(json)
            return PairingTicket(j.getInt("version"), j.getString("deviceId"), j.getString("displayName"),
                j.optString("hostName", ""), j.getString("lanEndpoint"), j.optString("relayEndpoint").ifBlank { null },
                j.getString("certificateSha256").replace(":", ""), j.getString("nonce"),
                Instant.parse(j.getString("expiresAt")))
        }
    }
}
