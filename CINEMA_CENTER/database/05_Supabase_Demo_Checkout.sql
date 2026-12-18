-- Hỗ trợ trang hóa đơn thanh toán mô phỏng qua mã QR (chạy trực tiếp trên Supabase, không cần Render).
-- Chạy lại nhiều lần vẫn an toàn.

begin;

create table if not exists cinebook."DemoCheckoutTokens" (
  "TokenHash"    character varying(64) not null,
  "BookingId"    character varying(128) not null,
  "UserId"       character varying(128) not null,
  "ExpiresAtUtc" timestamp with time zone not null,
  constraint "PK_DemoCheckoutTokens" primary key ("TokenHash"),
  constraint "FK_DemoCheckoutTokens_Bookings_BookingId" foreign key ("BookingId")
    references cinebook."Bookings" ("Id") on delete cascade,
  constraint "FK_DemoCheckoutTokens_Users_UserId" foreign key ("UserId")
    references cinebook."Users" ("Id") on delete cascade
);

create index if not exists "IX_DemoCheckoutTokens_BookingId" on cinebook."DemoCheckoutTokens" ("BookingId");
create index if not exists "IX_DemoCheckoutTokens_ExpiresAtUtc" on cinebook."DemoCheckoutTokens" ("ExpiresAtUtc");

alter table cinebook."DemoCheckoutTokens" enable row level security;
revoke all on table cinebook."DemoCheckoutTokens" from public, anon, authenticated;

create or replace function cinebook._demo_invoice_json(p_user_id text, p_booking_id text) returns jsonb
language plpgsql
security definer
set search_path = cinebook, pg_catalog
as $$
declare
  v_b cinebook."Bookings"%rowtype;
  v_s cinebook."Showtimes"%rowtype;
  v_movie text;
  v_cinema text;
  v_room text;
  v_status text;
  v_lines jsonb;
begin
  select * into v_b from cinebook."Bookings" where "Id" = p_booking_id and "UserId" = p_user_id;
  if not found then
    raise exception 'NOT_FOUND: Không tìm thấy đơn đặt vé.' using errcode = 'P0002';
  end if;

  select * into v_s from cinebook."Showtimes" where "Id" = v_b."ShowtimeId";
  select "Title" into v_movie from cinebook."Movies" where "Id" = v_s."MovieId";
  select a."Name", c."Name" into v_room, v_cinema
  from cinebook."Auditoriums" a
  left join cinebook."Cinemas" c on c."Id" = a."CinemaId"
  where a."Id" = v_s."AuditoriumId";

  if v_b."Status" = 'Pending' and (
    v_b."ExpiresAtUtc" <= now() or not exists (
      select 1 from cinebook."SeatHolds" h
      where h."HoldId" = v_b."IdempotencyKey"
        and h."UserId" = v_b."UserId"
        and h."ShowtimeId" = v_b."ShowtimeId"
        and h."ExpiresAtUtc" > now()
    )
  ) then
    v_status := 'Expired';
  else
    v_status := v_b."Status";
  end if;

  with seat_lines as (
    select 1 as grp, st."Row" || lpad(st."Number"::text, 4, '0') as sort_key,
           'Ghế ' || st."Row" || st."Number"::text as label, 1 as quantity, bs."Price" as unit_price
    from cinebook."BookingSeats" bs
    join cinebook."Seats" st on st."Id" = bs."SeatId"
    where bs."BookingId" = p_booking_id
  ),
  combo_lines as (
    select 2 as grp, c."Name" as sort_key,
           c."Name" as label, bc."Qty" as quantity, bc."UnitPrice" as unit_price
    from cinebook."BookingCombos" bc
    join cinebook."Combos" c on c."Id" = bc."ComboId"
    where bc."BookingId" = p_booking_id
  ),
  all_lines as (
    select * from seat_lines
    union all
    select * from combo_lines
  )
  select coalesce(jsonb_agg(
    jsonb_build_object('label', label, 'quantity', quantity, 'unitPrice', unit_price)
    order by grp, sort_key
  ), '[]'::jsonb) into v_lines
  from all_lines;

  return jsonb_build_object(
    'code', v_b."Code",
    'status', v_status,
    'totalAmount', v_b."TotalAmount",
    'expiresAt', v_b."ExpiresAtUtc",
    'movie', coalesce(v_movie, ''),
    'cinema', coalesce(v_cinema, ''),
    'auditorium', coalesce(v_room, ''),
    'startTime', to_char(v_s."StartTimeUtc" at time zone 'Asia/Ho_Chi_Minh', 'YYYY-MM-DD"T"HH24:MI:SS"+07:00"'),
    'lines', v_lines
  );
end;
$$;

revoke all on function cinebook._demo_invoice_json(text, text) from public, anon, authenticated;

create or replace function public.cinebook_create_checkout_token(
  p_session_token text,
  p_booking_id text
) returns jsonb
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_user_id text := cinebook._require_session(p_session_token);
  v_b cinebook."Bookings"%rowtype;
  v_token text;
  v_hash text;
begin
  select * into v_b from cinebook."Bookings" where "Id" = p_booking_id and "UserId" = v_user_id;
  if not found then
    raise exception 'NOT_FOUND: Không tìm thấy đơn đặt vé.' using errcode = 'P0002';
  end if;

  if v_b."Status" <> 'Pending' or v_b."ExpiresAtUtc" <= now() then
    raise exception 'CONFLICT: Đơn đặt vé đã hết hạn hoặc đã hoàn tất.' using errcode = '23514';
  end if;

  -- Dọn token cũ đã quá hạn lâu
  delete from cinebook."DemoCheckoutTokens" where "ExpiresAtUtc" < now() - interval '1 day';

  v_token := encode(extensions.gen_random_bytes(24), 'hex');
  v_hash := encode(extensions.digest(convert_to(v_token, 'UTF8'), 'sha256'), 'hex');

  insert into cinebook."DemoCheckoutTokens" ("TokenHash", "BookingId", "UserId", "ExpiresAtUtc")
  values (v_hash, v_b."Id", v_user_id, v_b."ExpiresAtUtc");

  return jsonb_build_object(
    'token', v_token,
    'expiresAt', v_b."ExpiresAtUtc",
    'totalAmount', v_b."TotalAmount",
    'code', v_b."Code"
  );
end;
$$;

create or replace function public.cinebook_checkout_invoice(p_token text) returns jsonb
language plpgsql
stable
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_hash text;
  v_rec cinebook."DemoCheckoutTokens"%rowtype;
begin
  if p_token is null or length(trim(p_token)) < 16 then
    raise exception 'NOT_FOUND: Liên kết thanh toán không còn hiệu lực.' using errcode = 'P0002';
  end if;

  v_hash := encode(extensions.digest(convert_to(trim(p_token), 'UTF8'), 'sha256'), 'hex');
  select * into v_rec from cinebook."DemoCheckoutTokens" where "TokenHash" = v_hash;
  if not found then
    raise exception 'NOT_FOUND: Liên kết thanh toán không còn hiệu lực.' using errcode = 'P0002';
  end if;

  return cinebook._demo_invoice_json(v_rec."UserId", v_rec."BookingId");
end;
$$;

create or replace function public.cinebook_checkout_pay(p_token text) returns jsonb
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_hash text;
  v_rec cinebook."DemoCheckoutTokens"%rowtype;
  v_b cinebook."Bookings"%rowtype;
  v_s cinebook."Showtimes"%rowtype;
begin
  if p_token is null or length(trim(p_token)) < 16 then
    raise exception 'NOT_FOUND: Liên kết thanh toán không còn hiệu lực.' using errcode = 'P0002';
  end if;

  v_hash := encode(extensions.digest(convert_to(trim(p_token), 'UTF8'), 'sha256'), 'hex');
  select * into v_rec from cinebook."DemoCheckoutTokens" where "TokenHash" = v_hash;
  if not found then
    raise exception 'NOT_FOUND: Liên kết thanh toán không còn hiệu lực.' using errcode = 'P0002';
  end if;

  select * into v_b from cinebook."Bookings" where "Id" = v_rec."BookingId" and "UserId" = v_rec."UserId";
  if not found then
    raise exception 'NOT_FOUND: Không tìm thấy đơn đặt vé.' using errcode = 'P0002';
  end if;

  select * into v_s from cinebook."Showtimes" where "Id" = v_b."ShowtimeId" for update;

  if v_b."Status" = 'Paid' then
    return cinebook._demo_invoice_json(v_rec."UserId", v_rec."BookingId");
  end if;

  if v_b."Status" <> 'Pending' or v_b."ExpiresAtUtc" <= now() or v_s."StartTimeUtc" <= now() then
    raise exception 'CONFLICT: Đơn đặt vé đã hết hạn.' using errcode = '23514';
  end if;

  if not exists (
    select 1 from cinebook."SeatHolds"
    where "HoldId" = v_b."IdempotencyKey" and "UserId" = v_rec."UserId" and "ShowtimeId" = v_b."ShowtimeId" and "ExpiresAtUtc" > now()
  ) then
    raise exception 'CONFLICT: Lượt giữ ghế đã hết hạn.' using errcode = '23514';
  end if;

  if exists (
    select 1 from cinebook."BookingSeats" bs1
    join cinebook."BookingSeats" bs2 on bs2."ShowtimeId" = bs1."ShowtimeId" and bs2."SeatId" = bs1."SeatId"
    where bs1."BookingId" = v_b."Id" and bs2."IsActive" and bs2."BookingId" <> v_b."Id"
  ) then
    raise exception 'CONFLICT: Ghế đã được người khác đặt.' using errcode = '23505';
  end if;

  update cinebook."Bookings" set "Status" = 'Paid' where "Id" = v_b."Id";
  update cinebook."BookingSeats" set "IsActive" = true where "BookingId" = v_b."Id";
  delete from cinebook."SeatHolds" where "HoldId" = v_b."IdempotencyKey" and "UserId" = v_rec."UserId";

  return cinebook._demo_invoice_json(v_rec."UserId", v_rec."BookingId");
end;
$$;

grant execute on function public.cinebook_create_checkout_token(text, text) to anon, authenticated;
grant execute on function public.cinebook_checkout_invoice(text) to anon, authenticated;
grant execute on function public.cinebook_checkout_pay(text) to anon, authenticated;

commit;

notify pgrst, 'reload schema';
