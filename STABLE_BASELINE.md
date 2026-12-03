# Línea Base Estable (v1.0.0) — Alertas Mercado Pago

**Fecha de verificación:** 2026-12-03 (19:58 hs ARG)  
**Commit base estable de `server/server.js`:** `39b0019` (restaurado en `c7e8dd4`, tag `v1.0.0-stable`)  
**Resultado verificado en producción:** Transferencias recibidas en **< 4 segundos** en horario pico (19:58 hs).

---

## Regla de Oro (NO TOCAR sin pruebas aisladas)

La consulta exacta a Mercado Pago en `server/server.js` que garantiza respuestas en **< 4 segundos** sin errores `504 Gateway Timeout` es:

```js
const searchUrl = 'https://api.mercadopago.com/v1/payments/search?sort=date_created&criteria=desc&status=approved&range=date_created&begin_date=NOW-1HOURS&end_date=NOW&limit=10';
```

Con intervalo de consulta de **`3000ms`** (3 segundos).

### Qué causó demoras (60s–300s) y errores `504 Gateway Timeout` (NO repetir):
1. **Quitar `range=date_created&begin_date=NOW-1HOURS&end_date=NOW`** o cambiar `sort=date_created` por `sort=date_approved`: obligó al buscador de Mercado Pago a recorrer meses de historial o índices secundarios lentos, disparando `504 Gateway Timeout` y demoras de 1 a 5 minutos.
2. **Cambiar `end_date=NOW` por `end_date=NOW%2B1HOURS`** o subir `limit` / agregar `&collector.id=...` en la URL de consulta.
3. **Bajar el intervalo a `2000ms`**: aumentó la presión sobre la API sin mejorar la velocidad.
4. **Filtrar `payerId === mpUserId` en JS**: bloqueó transferencias entrantes reales desde otros bancos/billeteras (`op=account_fund`, `poi=PSP_TRANSFER/INTER_PSP`), porque en esos casos Mercado Pago guarda tu propio `user_id` tanto en `collector_id` como en `payer.id`.

---

## Cómo hacer cambios futuros de forma segura

1. **Nunca modificar `searchUrl` ni el intervalo de `3000ms`** que ya están probados en `< 4s`.
2. **Hacer cambios de a UNO por vez** (por ejemplo, primero solo filtrar Point en JS, probar 2 transferencias reales en < 4s, y recién después evaluar el siguiente cambio).
3. **Cualquier filtro nuevo** (Point, egresos, etc.) debe hacerse **únicamente en memoria (JavaScript)** sobre el JSON ya devuelto por `searchUrl`, sin cambiar los parámetros HTTP enviados a Mercado Pago.
4. **Si algo se degrada**, siempre se puede volver en 1 comando a este estado estable:
   ```powershell
   git checkout v1.0.0-stable -- server/server.js
   ```
   *(Hacer rollback de `server.js` nunca afecta la base de datos de Supabase ni las sesiones de los clientes).*

---

## Pendientes conocidos para abordar de a uno (en próximas sesiones)
- [ ] Filtrar cobros con **Point** (`poi.type === 'POINT'`) únicamente en JS, sin tocar `searchUrl`.
- [ ] Revisar filtro de **egresos** únicamente en JS (sin bloquear `op=account_fund` / `INTER_PSP` de otros bancos).
- [ ] Probar el flujo de auto-actualización `v1.0.0 → v1.1.0` en `AlertasMP.exe`.
