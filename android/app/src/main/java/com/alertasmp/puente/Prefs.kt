package com.alertasmp.puente

import android.content.Context

object Prefs {
    private const val FILE_NAME = "alertasmp_puente_prefs"
    private const val KEY_LICENSE = "license_key"
    private const val KEY_SERVER_URL = "server_url"
    private const val KEY_ENABLED = "bridge_enabled"

    const val DEFAULT_SERVER_URL = "https://alertas-mercadopago.onrender.com"

    fun getLicenseKey(ctx: Context): String {
        return ctx.getSharedPreferences(FILE_NAME, Context.MODE_PRIVATE)
            .getString(KEY_LICENSE, "")
            ?.trim()
            ?.uppercase()
            ?: ""
    }

    fun getServerUrl(ctx: Context): String {
        val raw = ctx.getSharedPreferences(FILE_NAME, Context.MODE_PRIVATE)
            .getString(KEY_SERVER_URL, DEFAULT_SERVER_URL)
            ?.trim()
            ?.trimEnd('/')
            ?: DEFAULT_SERVER_URL
        return if (raw.isBlank()) DEFAULT_SERVER_URL else raw
    }

    fun isEnabled(ctx: Context): Boolean {
        return ctx.getSharedPreferences(FILE_NAME, Context.MODE_PRIVATE)
            .getBoolean(KEY_ENABLED, false)
    }

    fun saveConfig(ctx: Context, licenseKey: String, serverUrl: String, enabled: Boolean) {
        ctx.getSharedPreferences(FILE_NAME, Context.MODE_PRIVATE)
            .edit()
            .putString(KEY_LICENSE, licenseKey.trim().uppercase())
            .putString(KEY_SERVER_URL, serverUrl.trim().trimEnd('/'))
            .putBoolean(KEY_ENABLED, enabled)
            .apply()
    }

    fun setEnabled(ctx: Context, enabled: Boolean) {
        ctx.getSharedPreferences(FILE_NAME, Context.MODE_PRIVATE)
            .edit()
            .putBoolean(KEY_ENABLED, enabled)
            .apply()
    }
}
