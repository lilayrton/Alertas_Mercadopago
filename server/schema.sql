-- Ejecuta este SQL una sola vez en Supabase -> SQL Editor -> Run
create table if not exists public.clients (
  id uuid primary key default gen_random_uuid(),
  name text not null,
  notes text not null default '',
  license_key text unique not null,
  status text not null default 'active',
  expires_at timestamptz,
  session_token text unique,
  mp_user_id text,
  mp_account_label text not null default '',
  mp_access_token text not null default '',
  mp_refresh_token text not null default '',
  mp_token_expires_at bigint not null default 0,
  created_at timestamptz not null default now()
);

create index if not exists idx_clients_license_key on public.clients (license_key);
create index if not exists idx_clients_session_token on public.clients (session_token);
create index if not exists idx_clients_mp_user_id on public.clients (mp_user_id);
