package com.alertasmp.puente

import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.concurrent.CopyOnWriteArrayList

object BridgeLog {
    private val lines = CopyOnWriteArrayList<String>()
    @Volatile
    var onUpdate: (() -> Unit)? = null

    @Volatile
    var lastServerStatus: String = "Sin conectar todavia"

    private val timeFmt = SimpleDateFormat("HH:mm:ss.SSS", Locale.US)

    fun add(msg: String) {
        val entry = "[${timeFmt.format(Date())}] $msg"
        lines.add(0, entry)
        while (lines.size > 35) {
            lines.removeAt(lines.size - 1)
        }
        onUpdate?.invoke()
    }

    fun dump(): String {
        if (lines.isEmpty()) return "Esperando notificaciones de Mercado Pago..."
        return lines.joinToString("\n")
    }
}
