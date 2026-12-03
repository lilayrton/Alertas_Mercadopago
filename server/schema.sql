-- Ejecuta este SQL una sola vez en Supabase -> SQL Editor -> Run
create table if not exists public.clients (
  id uuid primary key default gen_random_uuid(),
  name text not null,
  notes text not null default '',
  license_key text unique not null,
  status text not null default 'active',
  expires_at timestamptz,
  session_token text unique,
  device_id text not null default '',
  device_name text not null default '',
  mp_user_id text,
  mp_account_label text not null default '',
  mp_access_token text not null default '',
  mp_refresh_token text not null default '',
  mp_token_expires_at bigint not null default 0,
  created_at timestamptz not null default now()
);

-- Si ya habias creado la tabla antes, estas lineas agregan las columnas nuevas sin borrar nada:
alter table public.clients add column if not exists device_id text not null default '';
alter table public.clients add column if not exists device_name text not null default '';

create index if not exists idx_clients_license_key on public.clients (license_key);
create index if not exists idx_clients_session_token on public.clients (session_token);
create index if not exists idx_clients_mp_user_id on public.clients (mp_user_id);
