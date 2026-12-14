package ru.pariskommune.admin.data

data class Device(
    val id: String,
    val name: String,
    val address: String,
    val os: String,
    val state: DeviceState,
    val cpuPercent: Int? = null,
    val memoryPercent: Int? = null,
    val note: String = ""
)

enum class DeviceState { ONLINE, OFFLINE, UNKNOWN }

/** Transport contract. Network implementation is intentionally not enabled until
 * the Windows Host pairing/authentication protocol is finalized. */
interface AdminRepository {
    suspend fun listDevices(): List<Device>
    suspend fun requestInventory(deviceId: String): Result<String>
    suspend fun requestMetrics(deviceId: String): Result<String>
}
