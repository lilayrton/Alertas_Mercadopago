package com.alertasmp.puente

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.wifi.WifiManager
import android.os.Build
import android.os.IBinder
import androidx.core.app.NotificationCompat
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import org.json.JSONObject

class KeepAliveService : Service() {

    companion object {
        private const val CHANNEL_ID = "alertasmp_puente_channel"
        private const val NOTIF_ID = 1042
        private const val PING_INTERVAL_MS = 25_000L

        @Volatile
        var isRunning: Boolean = false
            private set

        fun start(ctx: Context) {
            val intent = Intent(ctx, KeepAliveService::class.java)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                ctx.startForegroundService(intent)
            } else {
                ctx.startService(intent)
            }
        }

        fun stop(ctx: Context) {
            ctx.stopService(Intent(ctx, KeepAliveService::class.java))
        }
    }

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private var pingJob: Job? = null
    private var wifiLock: WifiManager.WifiLock? = null

    override fun onCreate() {
        super.onCreate()
        isRunning = true
        createNotificationChannel()
        startForegroundCompat()
        acquireLowLatencyWifiLock()
        startKeepAliveLoop()
        BridgeLog.add("Servicio puente iniciado (WiFi Low-Latency activo)")
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        return START_STICKY
    }

    private fun startForegroundCompat() {
        val openIntent = Intent(this, MainActivity::class.java)
        val pendingIntent = PendingIntent.getActivity(
            this,
            0,
            openIntent,
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )

        val notif: Notification = NotificationCompat.Builder(this, CHANNEL_ID)
            .setContentTitle("AlertasMP Puente activo")
            .setContentText("Escuchando transferencias de Mercado Pago en tiempo real")
            .setSmallIcon(android.R.drawable.stat_notify_sync_noanim)
            .setOngoing(true)
            .setPriority(NotificationCompat.PRIORITY_LOW)
            .setContentIntent(pendingIntent)
            .build()

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            startForeground(NOTIF_ID, notif, ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC)
        } else {
            startForeground(NOTIF_ID, notif)
        }
    }

    private fun createNotificationChannel() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val channel = NotificationChannel(
                CHANNEL_ID,
                "AlertasMP Puente",
                NotificationManager.IMPORTANCE_LOW
            ).apply {
                description = "Mantiene activa la conexion de baja latencia para alertas de Mercado Pago"
                setShowBadge(false)
            }
            val nm = getSystemService(NotificationManager::class.java)
            nm?.createNotificationChannel(channel)
        }
    }

    private fun acquireLowLatencyWifiLock() {
        try {
            val wm = applicationContext.getSystemService(Context.WIFI_SERVICE) as? WifiManager ?: return
            val mode = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                WifiManager.WIFI_MODE_FULL_LOW_LATENCY
            } else {
                @Suppress("DEPRECATION")
                WifiManager.WIFI_MODE_FULL_HIGH_PERF
            }
            wifiLock = wm.createWifiLock(mode, "AlertasMP:LowLatencyWifi").apply {
                setReferenceCounted(false)
                acquire()
            }
        } catch (e: Exception) {
            BridgeLog.add("Aviso WiFiLock: ${e.message}")
        }
    }

    private fun startKeepAliveLoop() {
        pingJob?.cancel()
        pingJob = scope.launch {
            while (isActive) {
                val license = Prefs.getLicenseKey(this@KeepAliveService)
                val url = Prefs.getServerUrl(this@KeepAliveService)
                if (license.isNotBlank()) {
                    val res = HttpBridgeClient.ping(url, license)
                    if (res.ok) {
                        val statusText = try {
                            val j = JSONObject(res.body)
                            val name = j.optString("clientName", "")
                            val pcOnline = j.optBoolean("pcOnline", false)
                            val pcLabel = if (pcOnline) "PC conectada" else "PC desconectada"
                            "Conectado ($name) · $pcLabel · ping ${res.rttMs}ms"
                        } catch (_: Exception) {
                            "Servidor OK · ping ${res.rttMs}ms"
                        }
                        BridgeLog.lastServerStatus = statusText
                        BridgeLog.onUpdate?.invoke()
                    } else {
                        BridgeLog.lastServerStatus = "Sin conexion (${res.httpCode}): ${res.error ?: "reintentando"}"
                        BridgeLog.onUpdate?.invoke()
                    }
                }
                delay(PING_INTERVAL_MS)
            }
        }
    }

    override fun onDestroy() {
        isRunning = false
        pingJob?.cancel()
        scope.cancel()
        try {
            if (wifiLock?.isHeld == true) wifiLock?.release()
        } catch (_: Exception) {}
        BridgeLog.add("Servicio puente detenido")
        super.onDestroy()
    }

    override fun onBind(intent: Intent?): IBinder? = null
}
