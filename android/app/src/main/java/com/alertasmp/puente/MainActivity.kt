package com.alertasmp.puente

import android.Manifest
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.Color
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.PowerManager
import android.provider.Settings
import android.widget.Button
import android.widget.EditText
import android.widget.TextView
import android.widget.Toast
import androidx.appcompat.app.AppCompatActivity
import androidx.core.app.ActivityCompat
import androidx.core.content.ContextCompat
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

class MainActivity : AppCompatActivity() {

    private val uiScope = CoroutineScope(SupervisorJob() + Dispatchers.Main)

    private lateinit var etLicenseKey: EditText
    private lateinit var etServerUrl: EditText
    private lateinit var btnSave: Button
    private lateinit var btnPermNotif: Button
    private lateinit var btnPermBattery: Button
    private lateinit var btnTestAlert: Button
    private lateinit var btnToggleService: Button

    private lateinit var tvStatusListener: TextView
    private lateinit var tvStatusBattery: TextView
    private lateinit var tvStatusService: TextView
    private lateinit var tvStatusServer: TextView
    private lateinit var tvLogs: TextView

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_main)

        etLicenseKey = findViewById(R.id.etLicenseKey)
        etServerUrl = findViewById(R.id.etServerUrl)
        btnSave = findViewById(R.id.btnSave)
        btnPermNotif = findViewById(R.id.btnPermNotif)
        btnPermBattery = findViewById(R.id.btnPermBattery)
        btnTestAlert = findViewById(R.id.btnTestAlert)
        btnToggleService = findViewById(R.id.btnToggleService)

        tvStatusListener = findViewById(R.id.tvStatusListener)
        tvStatusBattery = findViewById(R.id.tvStatusBattery)
        tvStatusService = findViewById(R.id.tvStatusService)
        tvStatusServer = findViewById(R.id.tvStatusServer)
        tvLogs = findViewById(R.id.tvLogs)

        etLicenseKey.setText(Prefs.getLicenseKey(this))
        etServerUrl.setText(Prefs.getServerUrl(this))

        requestPostNotificationsIfNeeded()

        btnSave.setOnClickListener {
            val key = etLicenseKey.text.toString().trim().uppercase()
            val url = etServerUrl.text.toString().trim().trimEnd('/').ifBlank { Prefs.DEFAULT_SERVER_URL }
            if (key.isBlank()) {
                Toast.makeText(this, "Ingresa tu clave de licencia (MP-XXXX-XXXX)", Toast.LENGTH_SHORT).show()
                return@setOnClickListener
            }
            Prefs.saveConfig(this, key, url, true)
            KeepAliveService.start(this)
            BridgeLog.add("Configuracion guardada ($key)")
            refreshStatus()
            if (!isNotificationListenerEnabled()) {
                Toast.makeText(this, "Ahora activa el Permiso de Notificaciones", Toast.LENGTH_LONG).show()
            }
        }

        btnPermNotif.setOnClickListener {
            startActivity(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS))
        }

        btnPermBattery.setOnClickListener {
            requestIgnoreBatteryOptimizations()
        }

        btnToggleService.setOnClickListener {
            if (KeepAliveService.isRunning) {
                Prefs.setEnabled(this, false)
                KeepAliveService.stop(this)
            } else {
                val key = etLicenseKey.text.toString().trim().uppercase()
                if (key.isBlank()) {
                    Toast.makeText(this, "Primero ingresa tu clave de licencia", Toast.LENGTH_SHORT).show()
                    return@setOnClickListener
                }
                val url = etServerUrl.text.toString().trim().trimEnd('/').ifBlank { Prefs.DEFAULT_SERVER_URL }
                Prefs.saveConfig(this, key, url, true)
                KeepAliveService.start(this)
            }
            refreshStatus()
        }

        btnTestAlert.setOnClickListener {
            val key = etLicenseKey.text.toString().trim().uppercase()
            val url = etServerUrl.text.toString().trim().trimEnd('/').ifBlank { Prefs.DEFAULT_SERVER_URL }
            if (key.isBlank()) {
                Toast.makeText(this, "Primero ingresa tu clave de licencia", Toast.LENGTH_SHORT).show()
                return@setOnClickListener
            }
            btnTestAlert.isEnabled = false
            uiScope.launch {
                val now = System.currentTimeMillis()
                val res = withContext(Dispatchers.IO) {
                    HttpBridgeClient.sendPushAlert(
                        url,
                        key,
                        "Recibiste \$ 2.000",
                        "De Prueba Android desde su cuenta de Mercado Pago.",
                        now
                    )
                }
                if (res.ok) {
                    BridgeLog.add("Prueba OK en ${res.rttMs}ms -> ${res.body.take(80)}")
                    Toast.makeText(this@MainActivity, "Enviado en ${res.rttMs} ms", Toast.LENGTH_SHORT).show()
                } else {
                    BridgeLog.add("Prueba fallo (${res.httpCode}): ${res.error ?: res.body.take(80)}")
                    Toast.makeText(this@MainActivity, "Error: ${res.error ?: res.httpCode}", Toast.LENGTH_LONG).show()
                }
                btnTestAlert.isEnabled = true
                refreshStatus()
            }
        }

        BridgeLog.onUpdate = {
            runOnUiThread { refreshStatus() }
        }
    }

    override fun onResume() {
        super.onResume()
        if (Prefs.isEnabled(this) && Prefs.getLicenseKey(this).isNotBlank() && !KeepAliveService.isRunning) {
            KeepAliveService.start(this)
        }
        refreshStatus()
    }

    override fun onDestroy() {
        BridgeLog.onUpdate = null
        uiScope.cancel()
        super.onDestroy()
    }

    private fun refreshStatus() {
        val notifOk = isNotificationListenerEnabled()
        tvStatusListener.text = if (notifOk) {
            "Notificaciones MP: ACTIVO"
        } else {
            "Notificaciones MP: FALTA PERMISO (toca boton 1)"
        }
        tvStatusListener.setTextColor(if (notifOk) Color.parseColor("#34D399") else Color.parseColor("#F87171"))

        val batOk = isIgnoringBatteryOptimizations()
        tvStatusBattery.text = if (batOk) {
            "Ahorro de bateria (Doze): DESACTIVADO (optimo)"
        } else {
            "Ahorro de bateria (Doze): ACTIVO (toca boton 2)"
        }
        tvStatusBattery.setTextColor(if (batOk) Color.parseColor("#34D399") else Color.parseColor("#FBBF24"))

        val running = KeepAliveService.isRunning
        tvStatusService.text = if (running) {
            "Servicio puente + WiFi Low-Latency: ACTIVO"
        } else {
            "Servicio puente: DETENIDO"
        }
        tvStatusService.setTextColor(if (running) Color.parseColor("#34D399") else Color.parseColor("#94A3B8"))
        btnToggleService.text = if (running) "Detener" else "Iniciar"

        tvStatusServer.text = "Servidor: ${BridgeLog.lastServerStatus}"
        tvLogs.text = BridgeLog.dump()
    }

    private fun isNotificationListenerEnabled(): Boolean {
        val flat = Settings.Secure.getString(contentResolver, "enabled_notification_listeners") ?: return false
        val cn = ComponentName(this, MpNotificationListener::class.java).flattenToString()
        return flat.contains(cn) || flat.contains(packageName)
    }

    private fun isIgnoringBatteryOptimizations(): Boolean {
        val pm = getSystemService(Context.POWER_SERVICE) as? PowerManager ?: return false
        return pm.isIgnoringBatteryOptimizations(packageName)
    }

    private fun requestIgnoreBatteryOptimizations() {
        try {
            val intent = Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS).apply {
                data = Uri.parse("package:$packageName")
            }
            startActivity(intent)
        } catch (_: Exception) {
            startActivity(Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS))
        }
    }

    private fun requestPostNotificationsIfNeeded() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            if (ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
                ActivityCompat.requestPermissions(this, arrayOf(Manifest.permission.POST_NOTIFICATIONS), 1001)
            }
        }
    }
}
