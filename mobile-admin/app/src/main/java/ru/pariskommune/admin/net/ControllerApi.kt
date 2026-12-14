package ru.pariskommune.admin.net

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.URL

/** Android talks to the controller only. It never addresses managed agents directly. */
class ControllerApi(private val baseUrl: String, private val bearerToken: String) {
    suspend fun events(limit: Int = 50): List<ControllerEvent> = withContext(Dispatchers.IO) {
        val json = requestJsonArray("/api/v1/mobile/events?limit=${limit.coerceIn(1, 200)}")
        (0 until json.length()).map { i ->
            val item = json.getJSONObject(i)
            ControllerEvent(item.optString("eventId"), item.optString("createdAtUtc"), item.optString("deviceId"), item.optString("code"), item.optString("severity"), item.optString("message"))
        }
    }

    suspend fun audit(limit: Int = 100): List<String> = withContext(Dispatchers.IO) {
        val json = requestJsonArray("/api/v1/mobile/audit?limit=${limit.coerceIn(1, 500)}")
        (0 until json.length()).map { i -> json.getJSONObject(i).toString() }
    }

    private fun requestJsonArray(path: String): org.json.JSONArray {
        require(baseUrl.startsWith("https://", true)) { "Разрешён только HTTPS" }
        require(bearerToken.length >= 32) { "Токен должен содержать не менее 32 символов" }
        val connection = (URL(baseUrl.trimEnd('/') + path).openConnection() as HttpURLConnection).apply {
            requestMethod = "GET"; connectTimeout = 7000; readTimeout = 10000
            setRequestProperty("Authorization", "Bearer $bearerToken")
            setRequestProperty("Accept", "application/json")
        }
        try {
            val code = connection.responseCode
            val stream = if (code in 200..299) connection.inputStream else connection.errorStream
            val body = stream?.bufferedReader()?.use { it.readText() }.orEmpty()
            if (code !in 200..299) throw IllegalStateException("Контроллер ответил HTTP $code")
            return org.json.JSONArray(body)
        } finally { connection.disconnect() }
    }

    suspend fun overview(): ControllerOverview = withContext(Dispatchers.IO) {
        require(baseUrl.startsWith("https://", true)) { "Разрешён только HTTPS" }
        require(bearerToken.length >= 32) { "Токен должен содержать не менее 32 символов" }
        val url = URL(baseUrl.trimEnd('/') + "/api/v1/mobile/overview")
        val connection = (url.openConnection() as HttpURLConnection).apply {
            requestMethod = "GET"
            connectTimeout = 7000
            readTimeout = 10000
            setRequestProperty("Authorization", "Bearer $bearerToken")
            setRequestProperty("Accept", "application/json")
        }
        try {
            val code = connection.responseCode
            val stream = if (code in 200..299) connection.inputStream else connection.errorStream
            val body = stream?.bufferedReader()?.use { it.readText() }.orEmpty()
            if (code !in 200..299) throw IllegalStateException("Контроллер ответил HTTP $code: ${body.take(240)}")
            val json = JSONObject(body)
            ControllerOverview(json.optString("controller"), json.optInt("connectedDevices"), json.optInt("totalDevices"))
        } finally { connection.disconnect() }
    }
}
data class ControllerOverview(val controllerName: String, val connectedDevices: Int, val totalDevices: Int)
data class ControllerEvent(val id: String, val createdAt: String, val deviceId: String, val code: String, val severity: String, val message: String)
