package com.alertasmp.puente

import android.app.Notification
import android.content.Context
import android.os.PowerManager
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import org.json.JSONObject
import java.util.concurrent.ConcurrentHashMap

class MpNotificationListener : NotificationListenerService() {

    companion object {
        private const val MP_PACKAGE = "com.mercadopago.wallet"
        private const val DEDUP_WINDOW_MS = 8000L
    }

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val recentFingerprints = ConcurrentHashMap<String, Long>()

    override fun onListenerConnected() {
        super.onListenerConnected()
        BridgeLog.add("Listener conectado al sistema Android")
    }

    override fun onListenerDisconnected() {
        super.onListenerDisconnected()
        BridgeLog.add("Listener desconectado")
    }

    override fun onNotificationPosted(sbn: StatusBarNotification?) {
        if (sbn == null) return
        val pkg = sbn.packageName?.lowercase().orEmpty()
        if (!pkg.contains("mercadopago") && !pkg.contains("mercadolibre")) return

        val notification = sbn.notification ?: return
        val isGroupSummary = (notification.flags and Notification.FLAG_GROUP_SUMMARY) != 0

        val notifiedAt = System.currentTimeMillis()
        val licenseKey = Prefs.getLicenseKey(this)
        if (licenseKey.isBlank() || !Prefs.isEnabled(this)) {
            return
        }

        val extras = notification.extras ?: return
        val title = extras.getCharSequence(Notification.EXTRA_TITLE)?.toString()?.trim().orEmpty()
        val bigText = extras.getCharSequence(Notification.EXTRA_BIG_TEXT)?.toString()?.trim().orEmpty()
        val shortText = extras.getCharSequence(Notification.EXTRA_TEXT)?.toString()?.trim().orEmpty()
        val textLines = extras.getCharSequenceArray(Notification.EXTRA_TEXT_LINES)
            ?.mapNotNull { it?.toString()?.trim() }
            ?.filter { it.isNotBlank() }
            ?.joinToString(" | ")
            .orEmpty()

        val text = listOf(bigText, shortText, textLines)
            .filter { it.isNotBlank() }
            .maxByOrNull { it.length }
            .orEmpty()

        if (title.isBlank() && text.isBlank()) return

        // Si es resumen de grupo y no contiene ningun monto ($), ignorarlo
        if (isGroupSummary && !title.contains("$") && !text.contains("$")) {
            return
        }

        // Deduplicar actualizaciones repetidas de la misma notificacion Android dentro de 8s
        val fingerprint = "$pkg|$title|$text"
        val prevAt = recentFingerprints[fingerprint]
        if (prevAt != null && (notifiedAt - prevAt) < DEDUP_WINDOW_MS) {
            return
        }
        recentFingerprints[fingerprint] = notifiedAt
        if (recentFingerprints.size > 50) {
            val cutoff = notifiedAt - 30_000L
            recentFingerprints.entries.removeIf { it.value < cutoff }
        }

        val serverUrl = Prefs.getServerUrl(this)
        BridgeLog.add("MP Push [$pkg]: \"$title\" | \"$text\"")

        scope.launch {
            val pm = getSystemService(Context.POWER_SERVICE) as? PowerManager
            val wl = pm?.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "AlertasMP:PushDispatch")
            try {
                wl?.acquire(5000L)
                val res = HttpBridgeClient.sendPushAlert(serverUrl, licenseKey, title, text, notifiedAt)
                if (res.ok) {
                    val summary = summarizeServerResponse(res.body)
                    BridgeLog.add("Enviado OK en ${res.rttMs}ms -> $summary")
                } else {
                    BridgeLog.add("Error envio (${res.httpCode}, ${res.rttMs}ms): ${res.error ?: res.body.take(80)}")
                }
            } finally {
                if (wl != null && wl.isHeld) {
                    try { wl.release() } catch (_: Exception) {}
                }
            }
        }
    }

    private fun summarizeServerResponse(body: String): String {
        return try {
            val json = JSONObject(body)
            when {
                json.optBoolean("sent", false) -> "ALERTA \$${json.opt("amount")} (srv=${json.optInt("serverMs", 0)}ms)"
                json.optBoolean("deduplicated", false) -> "Deduplicado (ya aviso Poll)"
                json.optBoolean("ignored", false) -> "Ignorado (${json.optString("reason")})"
                else -> body.take(60)
            }
        } catch (_: Exception) {
            body.take(60)
        }
    }

    override fun onDestroy() {
        super.onDestroy()
        scope.cancel()
    }
}
