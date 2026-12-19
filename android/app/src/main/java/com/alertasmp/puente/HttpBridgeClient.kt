package com.alertasmp.puente

import okhttp3.ConnectionPool
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Protocol
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import org.json.JSONObject
import java.io.IOException
import java.net.URLEncoder
import java.util.concurrent.TimeUnit

object HttpBridgeClient {
    private val jsonMediaType = "application/json; charset=utf-8".toMediaType()

    private val client: OkHttpClient = OkHttpClient.Builder()
        .connectionPool(ConnectionPool(4, 5, TimeUnit.MINUTES))
        .protocols(listOf(Protocol.HTTP_2, Protocol.HTTP_1_1))
        .connectTimeout(5, TimeUnit.SECONDS)
        .readTimeout(8, TimeUnit.SECONDS)
        .writeTimeout(5, TimeUnit.SECONDS)
        .retryOnConnectionFailure(true)
        .build()

    data class PushResult(
        val ok: Boolean,
        val httpCode: Int,
        val rttMs: Long,
        val body: String,
        val error: String? = null
    )

    fun ping(serverUrl: String, licenseKey: String): PushResult {
        val encoded = URLEncoder.encode(licenseKey, "UTF-8")
        val url = "${serverUrl.trimEnd('/')}/api/push-ping?license=$encoded"
        val req = Request.Builder()
            .url(url)
            .get()
            .build()

        val t0 = System.currentTimeMillis()
        return try {
            client.newCall(req).execute().use { resp ->
                val bodyStr = resp.body?.string().orEmpty()
                val rtt = System.currentTimeMillis() - t0
                PushResult(resp.isSuccessful, resp.code, rtt, bodyStr)
            }
        } catch (e: Exception) {
            PushResult(false, 0, System.currentTimeMillis() - t0, "", e.message ?: "Error de red")
        }
    }

    fun sendPushAlert(
        serverUrl: String,
        licenseKey: String,
        title: String,
        text: String,
        notifiedAt: Long
    ): PushResult {
        val url = "${serverUrl.trimEnd('/')}/api/push-alert"
        var lastErr: Exception? = null

        // Reintento rapido si el socket keep-alive fue cerrado por NAT/firewall
        for (attempt in 1..2) {
            val sentAt = System.currentTimeMillis()
            val payload = JSONObject().apply {
                put("licenseKey", licenseKey)
                put("title", title)
                put("text", text)
                put("notifiedAt", notifiedAt)
                put("sentAt", sentAt)
                put("client", "android-apk")
            }.toString()

            val req = Request.Builder()
                .url(url)
                .post(payload.toRequestBody(jsonMediaType))
                .build()

            try {
                client.newCall(req).execute().use { resp ->
                    val bodyStr = resp.body?.string().orEmpty()
                    val rtt = System.currentTimeMillis() - sentAt
                    return PushResult(resp.isSuccessful, resp.code, rtt, bodyStr)
                }
            } catch (e: IOException) {
                lastErr = e
            } catch (e: Exception) {
                return PushResult(false, 0, System.currentTimeMillis() - sentAt, "", e.message ?: "Error")
            }
        }

        return PushResult(false, 0, 0, "", lastErr?.message ?: "Fallo de conexion")
    }
}
