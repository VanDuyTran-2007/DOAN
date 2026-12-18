-- Thiết lập tầng RPC & bảo mật RLS trực tiếp trên Supabase cho CineBook.App.
-- Mục tiêu: CineBook.App kết nối thẳng vào https://rvxnmdmcmhcxjvjqstfx.supabase.co
-- bằng Publishable key (không cần Render, không cần chạy CineBook.Api local, không lộ mật khẩu DB).
-- Chạy lại nhiều lần vẫn an toàn (idempotent).

begin;

-- 1) Khóa chặt schema cinebook: bật RLS trên toàn bộ bảng và thu hồi quyền trực tiếp của anon/authenticated.
do $$
declare
  r record;
begin
  for r in
    select tablename from pg_tables where schemaname = 'cinebook'
  loop
    execute format('alter table cinebook.%I enable row level security', r.tablename);
  end loop;
end $$;

revoke all on schema cinebook from public, anon, authenticated;
revoke all on all tables in schema cinebook from public, anon, authenticated;
revoke all on all sequences in schema cinebook from public, anon, authenticated;
revoke all on all functions in schema cinebook from public, anon, authenticated;

-- Index tối ưu hiệu năng tra cứu phiên đăng nhập và suất chiếu.
create unique index if not exists "UX_DesktopSessions_RefreshHash" on cinebook."DesktopSessions" ("RefreshHash");
create index if not exists "IX_Showtimes_MovieId_StartTimeUtc" on cinebook."Showtimes" ("MovieId", "StartTimeUtc");
create index if not exists "IX_Showtimes_StartTimeUtc_Format" on cinebook."Showtimes" ("StartTimeUtc", "Format");

-- 2) Các hàm nội bộ trong schema cinebook (không mở ra Data API).

create or replace function cinebook._showtime_price(
  p_format text,
  p_start_utc timestamptz,
  p_fallback numeric
) returns numeric
language plpgsql
immutable
set search_path = cinebook, pg_catalog
as $$
declare
  v_local timestamp := p_start_utc at time zone 'Asia/Ho_Chi_Minh';
  v_base numeric;
  v_surcharge numeric := 0;
begin
  v_base := case p_format
    when 'TwoD' then 85000
    when 'ThreeD' then 120000
    when 'IMAX' then 150000
    when 'FourDX' then 170000
    else coalesce(p_fallback, 85000)
  end;

  if (extract(month from v_local)::int, extract(day from v_local)::int) in ((1,1), (4,30), (5,1), (9,2)) then
    v_surcharge := 20000;
  elsif extract(isodow from v_local)::int in (6, 7) then
    v_surcharge := 10000;
  end if;

  return v_base + v_surcharge;
end;
$$;

create or replace function cinebook._seat_kind(p_type text) returns text
language sql
immutable
set search_path = cinebook, pg_catalog
as $$
  select case upper(coalesce(p_type, ''))
    when 'VIP' then 'Vip'
    when 'COUPLE' then 'Couple'
    when 'SWEETBOX' then 'Couple'
    else 'Standard'
  end;
$$;

create or replace function cinebook._seat_price(p_base numeric, p_type text) returns numeric
language sql
immutable
set search_path = cinebook, pg_catalog
as $$
  select case cinebook._seat_kind(p_type)
    when 'Vip' then p_base + 25000
    when 'Couple' then p_base * 2 + 10000
    else p_base
  end;
$$;

create or replace function cinebook._member_discount(p_subtotal numeric, p_tier text) returns numeric
language sql
immutable
set search_path = cinebook, pg_catalog
as $$
  select round(
    p_subtotal * case lower(coalesce(p_tier, 'standard'))
      when 'silver' then 5
      when 'gold' then 10
      when 'platinum' then 20
      when 'vip' then 35
      else 0
    end / 100.0
  );
$$;

create or replace function cinebook._require_session(p_session_token text) returns text
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_hash text;
  v_user_id text;
begin
  if p_session_token is null or length(trim(p_session_token)) < 16 then
    raise exception 'UNAUTHORIZED: Bạn cần đăng nhập để tiếp tục.' using errcode = '42501';
  end if;

  v_hash := encode(extensions.digest(convert_to(trim(p_session_token), 'UTF8'), 'sha256'), 'hex');

  select u."Id" into v_user_id
  from cinebook."DesktopSessions" s
  join cinebook."Users" u on u."Id" = s."UserId"
  where s."RefreshHash" = v_hash
    and s."ExpiresAtUtc" > now()
    and not u."IsLocked"
    and s."UserVersion" = u."SessionVersion"
  limit 1;

  if v_user_id is null then
    raise exception 'UNAUTHORIZED: Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.' using errcode = '42501';
  end if;

  return v_user_id;
end;
$$;

create or replace function cinebook._issue_session(p_user_id text, p_user_version uuid) returns text
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_token text;
  v_hash text;
begin
  -- Dọn bớt phiên cũ đã hết hạn của user này
  delete from cinebook."DesktopSessions"
  where "UserId" = p_user_id and "ExpiresAtUtc" <= now();

  v_token := encode(extensions.gen_random_bytes(32), 'hex');
  v_hash := encode(extensions.digest(convert_to(v_token, 'UTF8'), 'sha256'), 'hex');

  insert into cinebook."DesktopSessions" ("Id", "UserId", "UserVersion", "RefreshHash", "ExpiresAtUtc")
  values (gen_random_uuid(), p_user_id, p_user_version, v_hash, now() + interval '7 days');

  return v_token;
end;
$$;

create or replace function cinebook._user_json(u cinebook."Users") returns jsonb
language sql
immutable
set search_path = cinebook, pg_catalog
as $$
  select jsonb_build_object(
    'id', u."Id",
    'fullName', u."FullName",
    'email', u."Email",
    'phone', coalesce(u."Phone", ''),
    'avatarUrl', coalesce(u."AvatarUrl", ''),
    'memberTier', coalesce(nullif(u."MemberTier", ''), 'Standard'),
    'requiresPasswordSetup', false
  );
$$;

create or replace function cinebook._profile_json(p_user_id text) returns jsonb
language plpgsql
security definer
set search_path = cinebook, pg_catalog
as $$
declare
  u cinebook."Users"%rowtype;
  v_spent numeric := 0;
  v_providers jsonb := '[]'::jsonb;
  v_remaining int;
begin
  select * into u from cinebook."Users" where "Id" = p_user_id;
  if not found then
    raise exception 'NOT_FOUND: Không tìm thấy tài khoản.' using errcode = 'P0002';
  end if;

  select coalesce(sum("TotalAmount"), 0) into v_spent
  from cinebook."Bookings"
  where "UserId" = p_user_id and "Status" = 'Paid';

  select coalesce(jsonb_agg("Provider" order by "Provider"), '[]'::jsonb) into v_providers
  from cinebook."ExternalLogins"
  where "UserId" = p_user_id;

  if u."AvatarCooldownUntilUtc" is not null and u."AvatarCooldownUntilUtc" > now() then
    v_remaining := 0;
  else
    v_remaining := greatest(0, 3 - coalesce(u."AvatarChanges", 0));
  end if;

  return jsonb_build_object(
    'id', u."Id",
    'fullName', u."FullName",
    'email', u."Email",
    'phone', coalesce(u."Phone", ''),
    'secondaryEmail1', u."SecondaryEmail1",
    'secondaryEmail2', u."SecondaryEmail2",
    'city', coalesce(u."City", ''),
    'district', coalesce(u."District", ''),
    'birthDate', case when u."BirthDate" is not null then to_char(u."BirthDate", 'YYYY-MM-DD') else null end,
    'memberTier', coalesce(nullif(u."MemberTier", ''), 'Standard'),
    'totalSpent', v_spent,
    'hasAvatar', (u."AvatarBytes" is not null and octet_length(u."AvatarBytes") > 0),
    'avatarCooldownUntil', case when u."AvatarCooldownUntilUtc" > now() then u."AvatarCooldownUntilUtc" else null end,
    'avatarChangesRemaining', v_remaining,
    'passwordCheckLocked', coalesce(u."PasswordCheckFailures", 0) >= 5,
    'requiresPasswordSetup', false,
    'linkedProviders', v_providers
  );
end;
$$;

create or replace function cinebook._booking_json(p_booking_id text) returns jsonb
language plpgsql
security definer
set search_path = cinebook, pg_catalog
as $$
declare
  v_result jsonb;
begin
  select jsonb_build_object(
    'id', b."Id",
    'code', b."Code",
    'movieTitle', coalesce(m."Title", ''),
    'cinemaName', coalesce(c."Name", ''),
    'auditoriumName', coalesce(a."Name", ''),
    'startTime', to_char(s."StartTimeUtc" at time zone 'Asia/Ho_Chi_Minh', 'YYYY-MM-DD"T"HH24:MI:SS"+07:00"'),
    'seatLabels', coalesce((
      select jsonb_agg(st."Row" || st."Number"::text order by st."Row", st."Number")
      from cinebook."BookingSeats" bs
      join cinebook."Seats" st on st."Id" = bs."SeatId"
      where bs."BookingId" = b."Id"
    ), '[]'::jsonb),
    'totalAmount', b."TotalAmount",
    'status', case
      when b."Status" = 'Pending' and (
        b."ExpiresAtUtc" <= now() or not exists (
          select 1 from cinebook."SeatHolds" h
          where h."HoldId" = b."IdempotencyKey"
            and h."UserId" = b."UserId"
            and h."ShowtimeId" = b."ShowtimeId"
            and h."ExpiresAtUtc" > now()
        )
      ) then 'Expired'
      else b."Status"
    end
  ) into v_result
  from cinebook."Bookings" b
  join cinebook."Showtimes" s on s."Id" = b."ShowtimeId"
  left join cinebook."Movies" m on m."Id" = s."MovieId"
  left join cinebook."Auditoriums" a on a."Id" = s."AuditoriumId"
  left join cinebook."Cinemas" c on c."Id" = a."CinemaId"
  where b."Id" = p_booking_id;

  return v_result;
end;
$$;

revoke all on all functions in schema cinebook from public, anon, authenticated;

-- 3) Các RPC công khai CHỈ ĐỌC danh mục (Movies, Brands, Cinemas, Showtimes, Seats, Combos).

create or replace function public.cinebook_movies() returns jsonb
language sql
stable
security definer
set search_path = cinebook, pg_catalog
as $$
  select coalesce(jsonb_agg(
    jsonb_build_object(
      'id', m."Id",
      'title', m."Title",
      'originalTitle', coalesce(m."OriginalTitle", ''),
      'posterUrl', coalesce(m."PosterUrl", ''),
      'backdropUrl', coalesce(m."BackdropUrl", ''),
      'trailerUrl', coalesce(m."TrailerUrl", ''),
      'durationMinutes', m."DurationMinutes",
      'ageRating', coalesce(nullif(m."AgeRating", ''), 'P'),
      'releaseDate', to_char(m."ReleaseDate", 'YYYY-MM-DD'),
      'rating', m."Rating",
      'status', coalesce(nullif(m."Status", ''), 'NowShowing'),
      'isHot', m."IsHot",
      'description', coalesce(m."Description", ''),
      'director', coalesce(m."Director", ''),
      'genres', coalesce((
        select jsonb_agg(mg."Genre" order by mg."Genre")
        from cinebook."MovieGenres" mg
        where mg."MovieId" = m."Id"
      ), '["Tình cảm"]'::jsonb),
      'cast', coalesce((
        select jsonb_agg(mc."ActorName" order by mc."SortOrder", mc."ActorName")
        from cinebook."MovieCast" mc
        where mc."MovieId" = m."Id"
      ), '[]'::jsonb),
      'placeholderColorHex', '#800020'
    )
    order by length(m."Id"), m."Id"
  ), '[]'::jsonb)
  from cinebook."Movies" m;
$$;

create or replace function public.cinebook_brands() returns jsonb
language sql
stable
security definer
set search_path = cinebook, pg_catalog
as $$
  select coalesce(jsonb_agg(
    jsonb_build_object(
      'id', b."Id",
      'name', b."Name",
      'logoUrl', coalesce(b."LogoUrl", ''),
      'themeColorHex', coalesce(b."ThemeColorHex", '#C8102E')
    )
    order by b."Id"
  ), '[]'::jsonb)
  from cinebook."Brands" b;
$$;

create or replace function public.cinebook_cinemas() returns jsonb
language sql
stable
security definer
set search_path = cinebook, pg_catalog
as $$
  select coalesce(jsonb_agg(
    jsonb_build_object(
      'id', c."Id",
      'brandId', c."BrandId",
      'name', c."Name",
      'address', coalesce(c."Address", ''),
      'city', coalesce(c."City", ''),
      'district', coalesce(c."District", ''),
      'latitude', c."Latitude",
      'longitude', c."Longitude",
      'brand', case when b."Id" is not null then jsonb_build_object(
        'id', b."Id",
        'name', b."Name",
        'logoUrl', coalesce(b."LogoUrl", ''),
        'themeColorHex', coalesce(b."ThemeColorHex", '#C8102E')
      ) else null end
    )
    order by c."Id"
  ), '[]'::jsonb)
  from cinebook."Cinemas" c
  left join cinebook."Brands" b on b."Id" = c."BrandId";
$$;

create or replace function public.cinebook_nearby_cinemas(
  p_lat double precision,
  p_lng double precision,
  p_radius_km double precision
) returns jsonb
language plpgsql
stable
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
begin
  if p_lat is null or p_lng is null or p_radius_km is null
     or p_lat < -90 or p_lat > 90 or p_lng < -180 or p_lng > 180
     or p_radius_km <= 0 or p_radius_km > 200 then
    raise exception 'BAD_REQUEST: Tọa độ hoặc bán kính tìm rạp không hợp lệ.' using errcode = '22023';
  end if;

  return coalesce((
    select jsonb_agg(item order by dist_km)
    from (
      select
        extensions.ST_Distance(
          extensions.ST_SetSRID(extensions.ST_MakePoint(c."Longitude", c."Latitude"), 4326)::extensions.geography,
          extensions.ST_SetSRID(extensions.ST_MakePoint(p_lng, p_lat), 4326)::extensions.geography
        ) / 1000.0 as dist_km,
        jsonb_build_object(
          'id', c."Id",
          'brandId', c."BrandId",
          'name', c."Name",
          'address', coalesce(c."Address", ''),
          'city', coalesce(c."City", ''),
          'district', coalesce(c."District", ''),
          'latitude', c."Latitude",
          'longitude', c."Longitude",
          'distanceKm', extensions.ST_Distance(
            extensions.ST_SetSRID(extensions.ST_MakePoint(c."Longitude", c."Latitude"), 4326)::extensions.geography,
            extensions.ST_SetSRID(extensions.ST_MakePoint(p_lng, p_lat), 4326)::extensions.geography
          ) / 1000.0,
          'brand', case when b."Id" is not null then jsonb_build_object(
            'id', b."Id",
            'name', b."Name",
            'logoUrl', coalesce(b."LogoUrl", ''),
            'themeColorHex', coalesce(b."ThemeColorHex", '#C8102E')
          ) else null end
        ) as item
      from cinebook."Cinemas" c
      left join cinebook."Brands" b on b."Id" = c."BrandId"
      where extensions.ST_DWithin(
        extensions.ST_SetSRID(extensions.ST_MakePoint(c."Longitude", c."Latitude"), 4326)::extensions.geography,
        extensions.ST_SetSRID(extensions.ST_MakePoint(p_lng, p_lat), 4326)::extensions.geography,
        p_radius_km * 1000.0
      )
    ) t
  ), '[]'::jsonb);
end;
$$;

create or replace function public.cinebook_movies_at_cinema(p_cinema_id text) returns jsonb
language plpgsql
stable
security definer
set search_path = cinebook, pg_catalog
as $$
begin
  if not exists (select 1 from cinebook."Cinemas" where "Id" = p_cinema_id) then
    raise exception 'NOT_FOUND: Không tìm thấy rạp.' using errcode = 'P0002';
  end if;

  return coalesce((
    select jsonb_agg(
      jsonb_build_object(
        'id', m."Id",
        'title', m."Title",
        'originalTitle', coalesce(m."OriginalTitle", ''),
        'posterUrl', coalesce(m."PosterUrl", ''),
        'backdropUrl', coalesce(m."BackdropUrl", ''),
        'trailerUrl', coalesce(m."TrailerUrl", ''),
        'durationMinutes', m."DurationMinutes",
        'ageRating', coalesce(nullif(m."AgeRating", ''), 'P'),
        'releaseDate', to_char(m."ReleaseDate", 'YYYY-MM-DD'),
        'rating', m."Rating",
        'status', coalesce(nullif(m."Status", ''), 'NowShowing'),
        'isHot', m."IsHot",
        'description', coalesce(m."Description", ''),
        'director', coalesce(m."Director", ''),
        'genres', coalesce((
          select jsonb_agg(mg."Genre" order by mg."Genre")
          from cinebook."MovieGenres" mg
          where mg."MovieId" = m."Id"
        ), '["Tình cảm"]'::jsonb),
        'cast', coalesce((
          select jsonb_agg(mc."ActorName" order by mc."SortOrder", mc."ActorName")
          from cinebook."MovieCast" mc
          where mc."MovieId" = m."Id"
        ), '[]'::jsonb),
        'placeholderColorHex', '#800020'
      )
      order by m."Title"
    )
    from cinebook."Movies" m
    where m."Status" = 'NowShowing'
      and exists (
        select 1
        from cinebook."Showtimes" s
        join cinebook."Auditoriums" a on a."Id" = s."AuditoriumId"
        where s."MovieId" = m."Id"
          and a."CinemaId" = p_cinema_id
          and s."EndTimeUtc" > now()
      )
  ), '[]'::jsonb);
end;
$$;

create or replace function public.cinebook_showtimes(
  p_movie_id text default null,
  p_cinema_id text default null,
  p_date date default null,
  p_upcoming boolean default true
) returns jsonb
language sql
stable
security definer
set search_path = cinebook, pg_catalog
as $$
  select coalesce(jsonb_agg(
    jsonb_build_object(
      'id', s."Id",
      'movieId', s."MovieId",
      'cinemaId', coalesce(a."CinemaId", ''),
      'auditoriumId', s."AuditoriumId",
      'auditoriumName', coalesce(a."Name", ''),
      'startTime', to_char(s."StartTimeUtc" at time zone 'Asia/Ho_Chi_Minh', 'YYYY-MM-DD"T"HH24:MI:SS"+07:00"'),
      'format', s."Format",
      'language', s."Language",
      'basePrice', cinebook._showtime_price(s."Format", s."StartTimeUtc", s."BasePrice")
    )
    order by s."StartTimeUtc"
  ), '[]'::jsonb)
  from cinebook."Showtimes" s
  left join cinebook."Auditoriums" a on a."Id" = s."AuditoriumId"
  where (p_movie_id is null or p_movie_id = '' or s."MovieId" = p_movie_id)
    and (p_cinema_id is null or p_cinema_id = '' or a."CinemaId" = p_cinema_id)
    and (not coalesce(p_upcoming, true) or s."StartTimeUtc" > now())
    and (
      p_date is null
      or (
        s."StartTimeUtc" >= (p_date::timestamp at time zone 'Asia/Ho_Chi_Minh')
        and s."StartTimeUtc" < ((p_date + 1)::timestamp at time zone 'Asia/Ho_Chi_Minh')
      )
    );
$$;

create or replace function public.cinebook_movie_ids_by_format(p_format text) returns jsonb
language sql
stable
security definer
set search_path = cinebook, pg_catalog
as $$
  select coalesce(jsonb_agg(distinct s."MovieId" order by s."MovieId"), '[]'::jsonb)
  from cinebook."Showtimes" s
  where s."StartTimeUtc" > now()
    and s."Format" = p_format;
$$;

create or replace function public.cinebook_showtime(p_showtime_id text) returns jsonb
language sql
stable
security definer
set search_path = cinebook, pg_catalog
as $$
  select jsonb_build_object(
    'id', s."Id",
    'movieId', s."MovieId",
    'cinemaId', coalesce(a."CinemaId", ''),
    'auditoriumId', s."AuditoriumId",
    'auditoriumName', coalesce(a."Name", ''),
    'startTime', to_char(s."StartTimeUtc" at time zone 'Asia/Ho_Chi_Minh', 'YYYY-MM-DD"T"HH24:MI:SS"+07:00"'),
    'format', s."Format",
    'language', s."Language",
    'basePrice', cinebook._showtime_price(s."Format", s."StartTimeUtc", s."BasePrice")
  )
  from cinebook."Showtimes" s
  left join cinebook."Auditoriums" a on a."Id" = s."AuditoriumId"
  where s."Id" = p_showtime_id;
$$;

create or replace function public.cinebook_seat_map(p_showtime_id text) returns jsonb
language plpgsql
stable
security definer
set search_path = cinebook, pg_catalog
as $$
declare
  v_showtime cinebook."Showtimes"%rowtype;
  v_room cinebook."Auditoriums"%rowtype;
  v_base numeric;
  v_rows jsonb;
begin
  select * into v_showtime from cinebook."Showtimes" where "Id" = p_showtime_id;
  if not found then
    raise exception 'NOT_FOUND: Suất chiếu không tồn tại.' using errcode = 'P0002';
  end if;

  select * into v_room from cinebook."Auditoriums" where "Id" = v_showtime."AuditoriumId";
  v_base := cinebook._showtime_price(v_showtime."Format", v_showtime."StartTimeUtc", v_showtime."BasePrice");

  select coalesce(jsonb_agg(
    jsonb_build_object(
      'label', r."Row",
      'seats', r.seats
    )
    order by r."Row"
  ), '[]'::jsonb) into v_rows
  from (
    select
      st."Row",
      jsonb_agg(
        jsonb_build_object(
          'id', st."Id",
          'row', st."Row",
          'number', st."Number",
          'type', cinebook._seat_kind(st."Type"),
          'status', case
            when not st."IsAvailable" then 'Unavailable'
            when exists (
              select 1 from cinebook."BookingSeats" bs
              where bs."ShowtimeId" = p_showtime_id and bs."SeatId" = st."Id" and bs."IsActive"
            ) then 'Booked'
            when exists (
              select 1 from cinebook."SeatHoldSeats" shs
              join cinebook."SeatHolds" sh on sh."HoldId" = shs."HoldId"
              where shs."ShowtimeId" = p_showtime_id and shs."SeatId" = st."Id" and sh."ExpiresAtUtc" > now()
            ) then 'Holding'
            else 'Available'
          end,
          'price', cinebook._seat_price(v_base, st."Type"),
          'gridColumn', st."GridColumn",
          'columnSpan', st."ColumnSpan"
        )
        order by st."Number"
      ) as seats
    from cinebook."Seats" st
    where st."AuditoriumId" = v_showtime."AuditoriumId"
    group by st."Row"
  ) r;

  return jsonb_build_object(
    'showtimeId', p_showtime_id,
    'auditoriumName', coalesce(v_room."Name", 'Phòng 1'),
    'totalColumns', coalesce(v_room."TotalColumns", 15),
    'rows', v_rows
  );
end;
$$;

create or replace function public.cinebook_combos() returns jsonb
language sql
stable
security definer
set search_path = cinebook, pg_catalog
as $$
  select coalesce(jsonb_agg(
    jsonb_build_object(
      'id', c."Id",
      'name', c."Name",
      'description', coalesce(c."Description", ''),
      'price', c."Price",
      'imageUrl', coalesce(c."ImageUrl", '')
    )
    order by c."Price"
  ), '[]'::jsonb)
  from cinebook."Combos" c;
$$;

-- 4) Các RPC tài khoản & phiên đăng nhập (dùng bcrypt + session token băm SHA-256).

create or replace function public.cinebook_sign_up(
  p_full_name text,
  p_email text,
  p_phone text,
  p_birth_date date,
  p_password text
) returns jsonb
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_name text := trim(coalesce(p_full_name, ''));
  v_email text := lower(trim(coalesce(p_email, '')));
  v_phone text := regexp_replace(trim(coalesce(p_phone, '')), '[^0-9+]', '', 'g');
  v_id text;
  v_ver uuid := gen_random_uuid();
  v_user cinebook."Users"%rowtype;
  v_token text;
begin
  if length(v_name) < 2 then
    return jsonb_build_object('success', false, 'error', 'Vui lòng nhập họ tên đầy đủ.');
  end if;
  if v_email = '' or position('@' in v_email) < 2 then
    return jsonb_build_object('success', false, 'error', 'Địa chỉ email không hợp lệ.');
  end if;
  if length(v_phone) < 9 then
    return jsonb_build_object('success', false, 'error', 'Số điện thoại không hợp lệ.');
  end if;
  if coalesce(length(p_password), 0) < 6 then
    return jsonb_build_object('success', false, 'error', 'Mật khẩu phải có ít nhất 6 ký tự.');
  end if;
  if p_birth_date is not null and p_birth_date > current_date then
    return jsonb_build_object('success', false, 'error', 'Ngày sinh không hợp lệ.');
  end if;

  if exists (select 1 from cinebook."Users" where lower("Email") = v_email) then
    return jsonb_build_object('success', false, 'error', 'Email này đã được đăng ký.');
  end if;
  if exists (select 1 from cinebook."Users" where "Phone" = v_phone) then
    return jsonb_build_object('success', false, 'error', 'Số điện thoại này đã được đăng ký.');
  end if;

  v_id := 'u_' || replace(gen_random_uuid()::text, '-', '');

  insert into cinebook."Users" (
    "Id", "FullName", "Email", "Phone", "PasswordHash", "AvatarUrl",
    "AvatarChanges", "City", "District", "PasswordCheckFailures",
    "SessionVersion", "MemberTier", "BirthDate", "IsLocked", "CreatedAtUtc"
  ) values (
    v_id, v_name, v_email, v_phone,
    extensions.crypt(p_password, extensions.gen_salt('bf', 10)),
    '', 0, '', '', 0, v_ver, 'Standard', p_birth_date, false, now()
  )
  returning * into v_user;

  v_token := cinebook._issue_session(v_user."Id", v_user."SessionVersion");

  return jsonb_build_object(
    'success', true,
    'error', null,
    'user', cinebook._user_json(v_user),
    'sessionToken', v_token
  );
end;
$$;

create or replace function public.cinebook_sign_in(
  p_identity text,
  p_password text
) returns jsonb
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_id_in text := trim(coalesce(p_identity, ''));
  v_phone_in text := regexp_replace(v_id_in, '[^0-9+]', '', 'g');
  v_user cinebook."Users"%rowtype;
  v_token text;
begin
  if v_id_in = '' or coalesce(p_password, '') = '' then
    return jsonb_build_object('success', false, 'error', 'Vui lòng nhập đầy đủ tài khoản và mật khẩu.', 'invalidCredentials', true);
  end if;

  select * into v_user
  from cinebook."Users"
  where lower("Email") = lower(v_id_in)
     or (v_phone_in <> '' and "Phone" = v_phone_in)
  limit 1;

  if not found then
    return jsonb_build_object('success', false, 'error', 'Sai email/số điện thoại hoặc mật khẩu.', 'invalidCredentials', true);
  end if;

  if v_user."IsLocked" then
    return jsonb_build_object('success', false, 'error', 'Tài khoản đang bị khóa.', 'invalidCredentials', false);
  end if;

  if v_user."PasswordHash" like 'AQAAAA%' then
    return jsonb_build_object(
      'success', false,
      'error', 'Tài khoản cũ tạo từ máy chủ trước đây chưa tương thích mật khẩu trực tiếp. Vui lòng đăng ký tài khoản mới.',
      'invalidCredentials', true
    );
  end if;

  if v_user."PasswordHash" is null
     or extensions.crypt(p_password, v_user."PasswordHash") <> v_user."PasswordHash" then
    return jsonb_build_object('success', false, 'error', 'Sai email/số điện thoại hoặc mật khẩu.', 'invalidCredentials', true);
  end if;

  v_token := cinebook._issue_session(v_user."Id", v_user."SessionVersion");

  return jsonb_build_object(
    'success', true,
    'error', null,
    'user', cinebook._user_json(v_user),
    'sessionToken', v_token,
    'invalidCredentials', false
  );
end;
$$;

create or replace function public.cinebook_me(p_session_token text) returns jsonb
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_user_id text := cinebook._require_session(p_session_token);
  v_user cinebook."Users"%rowtype;
begin
  select * into v_user from cinebook."Users" where "Id" = v_user_id;
  return cinebook._user_json(v_user);
end;
$$;

create or replace function public.cinebook_sign_out(p_session_token text) returns jsonb
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_hash text;
begin
  if p_session_token is not null and length(trim(p_session_token)) >= 16 then
    v_hash := encode(extensions.digest(convert_to(trim(p_session_token), 'UTF8'), 'sha256'), 'hex');
    delete from cinebook."DesktopSessions" where "RefreshHash" = v_hash;
  end if;
  return jsonb_build_object('ok', true);
end;
$$;

create or replace function public.cinebook_get_profile(p_session_token text) returns jsonb
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_user_id text := cinebook._require_session(p_session_token);
begin
  return cinebook._profile_json(v_user_id);
end;
$$;

create or replace function public.cinebook_save_profile(
  p_session_token text,
  p_full_name text,
  p_email text,
  p_phone text,
  p_secondary_email1 text,
  p_secondary_email2 text,
  p_city text,
  p_district text,
  p_birth_date date default null
) returns jsonb
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_user_id text := cinebook._require_session(p_session_token);
  v_name text := trim(coalesce(p_full_name, ''));
  v_email text := lower(trim(coalesce(p_email, '')));
  v_phone text := regexp_replace(trim(coalesce(p_phone, '')), '[^0-9+]', '', 'g');
begin
  if length(v_name) < 2 then
    raise exception 'BAD_REQUEST: Vui lòng nhập họ tên hợp lệ.' using errcode = '22023';
  end if;
  if v_email = '' or position('@' in v_email) < 2 then
    raise exception 'BAD_REQUEST: Email không hợp lệ.' using errcode = '22023';
  end if;
  if exists (select 1 from cinebook."Users" where lower("Email") = v_email and "Id" <> v_user_id) then
    raise exception 'CONFLICT: Email này đã thuộc tài khoản khác.' using errcode = '23505';
  end if;
  if v_phone <> '' and exists (select 1 from cinebook."Users" where "Phone" = v_phone and "Id" <> v_user_id) then
    raise exception 'CONFLICT: Số điện thoại này đã thuộc tài khoản khác.' using errcode = '23505';
  end if;

  update cinebook."Users"
  set
    "FullName" = v_name,
    "Email" = v_email,
    "Phone" = v_phone,
    "SecondaryEmail1" = nullif(trim(coalesce(p_secondary_email1, '')), ''),
    "SecondaryEmail2" = nullif(trim(coalesce(p_secondary_email2, '')), ''),
    "City" = trim(coalesce(p_city, '')),
    "District" = trim(coalesce(p_district, '')),
    "BirthDate" = coalesce(p_birth_date, "BirthDate")
  where "Id" = v_user_id;

  return cinebook._profile_json(v_user_id);
end;
$$;

create or replace function public.cinebook_upload_avatar(
  p_session_token text,
  p_avatar_base64 text
) returns jsonb
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_user_id text := cinebook._require_session(p_session_token);
  v_bytes bytea;
  v_u cinebook."Users"%rowtype;
  v_changes int;
  v_cooldown timestamptz;
begin
  if p_avatar_base64 is null or length(p_avatar_base64) = 0 then
    raise exception 'BAD_REQUEST: Ảnh đại diện trống.' using errcode = '22023';
  end if;

  v_bytes := decode(p_avatar_base64, 'base64');
  if octet_length(v_bytes) > 2097152 then
    raise exception 'BAD_REQUEST: Ảnh đại diện tối đa 2 MB.' using errcode = '22023';
  end if;

  select * into v_u from cinebook."Users" where "Id" = v_user_id for update;
  if v_u."AvatarCooldownUntilUtc" is not null and v_u."AvatarCooldownUntilUtc" > now() then
    raise exception 'CONFLICT: Bạn đã hết lượt đổi ảnh đại diện trong 24 giờ.' using errcode = '23514';
  end if;

  v_changes := case
    when v_u."AvatarCooldownUntilUtc" is not null and v_u."AvatarCooldownUntilUtc" <= now() then 1
    else coalesce(v_u."AvatarChanges", 0) + 1
  end;
  v_cooldown := case when v_changes >= 3 then now() + interval '24 hours' else null end;

  update cinebook."Users"
  set
    "AvatarBytes" = v_bytes,
    "AvatarContentType" = 'image/png',
    "AvatarChanges" = case when v_changes >= 3 then 0 else v_changes end,
    "AvatarCooldownUntilUtc" = v_cooldown
  where "Id" = v_user_id;

  return cinebook._profile_json(v_user_id);
end;
$$;

create or replace function public.cinebook_get_avatar(p_session_token text) returns text
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_user_id text := cinebook._require_session(p_session_token);
  v_bytes bytea;
begin
  select "AvatarBytes" into v_bytes from cinebook."Users" where "Id" = v_user_id;
  if v_bytes is null or octet_length(v_bytes) = 0 then
    return null;
  end if;
  return replace(encode(v_bytes, 'base64'), E'\n', '');
end;
$$;

create or replace function public.cinebook_get_vouchers(p_session_token text) returns jsonb
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_user_id text := cinebook._require_session(p_session_token);
begin
  return coalesce((
    select jsonb_agg(
      jsonb_build_object(
        'code', v."Code",
        'title', v."Title",
        'description', coalesce(v."Description", ''),
        'endsAtUtc', v."EndsAtUtc"
      )
      order by v."EndsAtUtc"
    )
    from cinebook."Vouchers" v
    where v."StartsAtUtc" <= now() and v."EndsAtUtc" > now()
  ), '[]'::jsonb);
end;
$$;

create or replace function public.cinebook_verify_password(
  p_session_token text,
  p_password text
) returns jsonb
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_user_id text := cinebook._require_session(p_session_token);
  v_u cinebook."Users"%rowtype;
begin
  select * into v_u from cinebook."Users" where "Id" = v_user_id for update;
  if coalesce(v_u."PasswordCheckFailures", 0) >= 5 then
    raise exception 'FORBIDDEN: Bạn đã nhập sai mật khẩu quá số lần cho phép.' using errcode = '42501';
  end if;

  if v_u."PasswordHash" is null
     or v_u."PasswordHash" like 'AQAAAA%'
     or extensions.crypt(coalesce(p_password, ''), v_u."PasswordHash") <> v_u."PasswordHash" then
    update cinebook."Users" set "PasswordCheckFailures" = coalesce("PasswordCheckFailures", 0) + 1 where "Id" = v_user_id;
    raise exception 'BAD_REQUEST: Mật khẩu hiện tại không đúng.' using errcode = '22023';
  end if;

  update cinebook."Users" set "PasswordCheckFailures" = 0 where "Id" = v_user_id;
  return jsonb_build_object('ok', true);
end;
$$;

create or replace function public.cinebook_change_password(
  p_session_token text,
  p_current_password text,
  p_new_password text
) returns jsonb
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_user_id text := cinebook._require_session(p_session_token);
  v_u cinebook."Users"%rowtype;
  v_new_ver uuid := gen_random_uuid();
  v_new_token text;
begin
  if coalesce(length(p_new_password), 0) < 6 then
    raise exception 'BAD_REQUEST: Mật khẩu mới phải có ít nhất 6 ký tự.' using errcode = '22023';
  end if;

  select * into v_u from cinebook."Users" where "Id" = v_user_id for update;
  if v_u."PasswordHash" is null
     or v_u."PasswordHash" like 'AQAAAA%'
     or extensions.crypt(coalesce(p_current_password, ''), v_u."PasswordHash") <> v_u."PasswordHash" then
    raise exception 'BAD_REQUEST: Mật khẩu hiện tại không đúng.' using errcode = '22023';
  end if;

  update cinebook."Users"
  set
    "PasswordHash" = extensions.crypt(p_new_password, extensions.gen_salt('bf', 10)),
    "PasswordCheckFailures" = 0,
    "SessionVersion" = v_new_ver
  where "Id" = v_user_id;

  delete from cinebook."DesktopSessions" where "UserId" = v_user_id;
  v_new_token := cinebook._issue_session(v_user_id, v_new_ver);

  return jsonb_build_object('ok', true, 'sessionToken', v_new_token);
end;
$$;

-- 5) Các RPC giữ ghế, đặt vé, thanh toán demo và Vé của tôi.

create or replace function public.cinebook_hold_seats(
  p_session_token text,
  p_showtime_id text,
  p_seat_ids text[]
) returns jsonb
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_user_id text := cinebook._require_session(p_session_token);
  v_showtime cinebook."Showtimes"%rowtype;
  v_seat_count int;
  v_valid_count int;
  v_occupied_ids text[];
  v_gap_label text;
  v_expires timestamptz;
  v_hold_id text;
begin
  if p_seat_ids is null or array_length(p_seat_ids, 1) is null or array_length(p_seat_ids, 1) < 1 or array_length(p_seat_ids, 1) > 8 then
    raise exception 'BAD_REQUEST: Hãy chọn từ 1 đến 8 ghế.' using errcode = '22023';
  end if;

  select count(distinct x) into v_seat_count from unnest(p_seat_ids) as x;
  if v_seat_count <> array_length(p_seat_ids, 1) then
    raise exception 'BAD_REQUEST: Danh sách ghế bị trùng lặp.' using errcode = '22023';
  end if;

  -- Khóa hàng suất chiếu để tránh tranh chấp giữ cùng ghế
  select * into v_showtime from cinebook."Showtimes" where "Id" = p_showtime_id for update;
  if not found then
    raise exception 'NOT_FOUND: Suất chiếu không tồn tại.' using errcode = 'P0002';
  end if;

  if v_showtime."StartTimeUtc" <= now() then
    raise exception 'CONFLICT: Suất chiếu đã bắt đầu.' using errcode = '23514';
  end if;

  select count(*) into v_valid_count
  from cinebook."Seats"
  where "AuditoriumId" = v_showtime."AuditoriumId"
    and "IsAvailable"
    and "Id" = any(p_seat_ids);

  if v_valid_count <> v_seat_count then
    raise exception 'BAD_REQUEST: Có ghế không hợp lệ hoặc không thuộc phòng chiếu.' using errcode = '22023';
  end if;

  -- Dọn các lượt giữ ghế đã hết hạn của suất chiếu này
  delete from cinebook."SeatHolds" where "ShowtimeId" = p_showtime_id and "ExpiresAtUtc" <= now();

  select coalesce(array_agg(distinct sid), '{}'::text[]) into v_occupied_ids
  from (
    select bs."SeatId" as sid from cinebook."BookingSeats" bs
    where bs."ShowtimeId" = p_showtime_id and bs."IsActive"
    union all
    select shs."SeatId" as sid from cinebook."SeatHoldSeats" shs
    join cinebook."SeatHolds" sh on sh."HoldId" = shs."HoldId"
    where shs."ShowtimeId" = p_showtime_id and sh."ExpiresAtUtc" > now()
  ) occ;

  if p_seat_ids && v_occupied_ids then
    raise exception 'CONFLICT: Một hoặc nhiều ghế đã được giữ hoặc đặt.' using errcode = '23505';
  end if;

  select gap_label into v_gap_label
  from (
    select
      st."Row" || st."Number"::text as gap_label,
      st."GridColumn" as col,
      st."ColumnSpan" as span,
      (not st."IsAvailable" or st."Id" = any(p_seat_ids) or st."Id" = any(v_occupied_ids)) as is_taken,
      lag(st."GridColumn" + st."ColumnSpan") over (partition by st."Row" order by st."GridColumn") as prev_end,
      lead(st."GridColumn") over (partition by st."Row" order by st."GridColumn") as next_start,
      lag(not st."IsAvailable" or st."Id" = any(p_seat_ids) or st."Id" = any(v_occupied_ids)) over (partition by st."Row" order by st."GridColumn") as prev_taken,
      lead(not st."IsAvailable" or st."Id" = any(p_seat_ids) or st."Id" = any(v_occupied_ids)) over (partition by st."Row" order by st."GridColumn") as next_taken,
      lag(st."Id" = any(p_seat_ids)) over (partition by st."Row" order by st."GridColumn") as prev_sel,
      lead(st."Id" = any(p_seat_ids)) over (partition by st."Row" order by st."GridColumn") as next_sel
    from cinebook."Seats" st
    where st."AuditoriumId" = v_showtime."AuditoriumId"
  ) g
  where not g.is_taken
    and g.prev_end = g.col
    and g.col + g.span = g.next_start
    and coalesce(g.prev_taken, false)
    and coalesce(g.next_taken, false)
    and (coalesce(g.prev_sel, false) or coalesce(g.next_sel, false))
  limit 1;

  if v_gap_label is not null then
    raise exception 'BAD_REQUEST: Không để trống một ghế lẻ (%).', v_gap_label using errcode = '22023';
  end if;

  v_expires := least(now() + interval '10 minutes', v_showtime."StartTimeUtc");
  v_hold_id := replace(gen_random_uuid()::text, '-', '');

  insert into cinebook."SeatHolds" ("HoldId", "ShowtimeId", "UserId", "CreatedAtUtc", "ExpiresAtUtc")
  values (v_hold_id, p_showtime_id, v_user_id, now(), v_expires);

  insert into cinebook."SeatHoldSeats" ("HoldId", "SeatId", "ShowtimeId")
  select v_hold_id, sid, p_showtime_id from unnest(p_seat_ids) as sid;

  return jsonb_build_object(
    'holdId', v_hold_id,
    'expiresAt', v_expires
  );
exception
  when unique_violation then
    raise exception 'CONFLICT: Một hoặc nhiều ghế đã được giữ hoặc đặt.' using errcode = '23505';
end;
$$;

create or replace function public.cinebook_release_hold(
  p_session_token text,
  p_hold_id text
) returns jsonb
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_user_id text := cinebook._require_session(p_session_token);
begin
  delete from cinebook."SeatHolds" where "HoldId" = p_hold_id and "UserId" = v_user_id;
  return jsonb_build_object('ok', true);
end;
$$;

create or replace function public.cinebook_create_booking(
  p_session_token text,
  p_showtime_id text,
  p_hold_id text,
  p_seat_ids text[],
  p_combos jsonb default '{}'::jsonb
) returns jsonb
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_user_id text := cinebook._require_session(p_session_token);
  v_showtime cinebook."Showtimes"%rowtype;
  v_hold cinebook."SeatHolds"%rowtype;
  v_existing_id text;
  v_booking_id text;
  v_base numeric;
  v_seats_total numeric := 0;
  v_combos_total numeric := 0;
  v_subtotal numeric := 0;
  v_tier text;
  v_total numeric := 0;
  v_held_count int;
  v_req_count int;
  v_combo_req_count int := 0;
  v_combo_valid_count int := 0;
begin
  if p_hold_id is null or trim(p_hold_id) = '' or p_seat_ids is null or array_length(p_seat_ids, 1) < 1 or array_length(p_seat_ids, 1) > 8 then
    raise exception 'BAD_REQUEST: Thông tin đặt vé không hợp lệ.' using errcode = '22023';
  end if;

  select * into v_showtime from cinebook."Showtimes" where "Id" = p_showtime_id for update;
  if not found then
    raise exception 'NOT_FOUND: Suất chiếu không tồn tại.' using errcode = 'P0002';
  end if;

  -- Idempotency theo (UserId, ShowtimeId, HoldId)
  select "Id" into v_existing_id
  from cinebook."Bookings"
  where "UserId" = v_user_id and "ShowtimeId" = p_showtime_id and "IdempotencyKey" = p_hold_id
  limit 1;

  if v_existing_id is not null then
    return cinebook._booking_json(v_existing_id);
  end if;

  select * into v_hold
  from cinebook."SeatHolds"
  where "HoldId" = p_hold_id and "ShowtimeId" = p_showtime_id and "UserId" = v_user_id and "ExpiresAtUtc" > now();

  if not found then
    raise exception 'CONFLICT: Lượt giữ ghế không hợp lệ hoặc đã hết hạn.' using errcode = '23514';
  end if;

  select count(*) into v_held_count from cinebook."SeatHoldSeats" where "HoldId" = p_hold_id;
  select count(*) into v_req_count from cinebook."SeatHoldSeats" where "HoldId" = p_hold_id and "SeatId" = any(p_seat_ids);
  if v_held_count <> array_length(p_seat_ids, 1) or v_req_count <> v_held_count then
    raise exception 'CONFLICT: Danh sách ghế khác với ghế đã giữ.' using errcode = '23514';
  end if;

  if exists (
    select 1 from cinebook."BookingSeats"
    where "ShowtimeId" = p_showtime_id and "IsActive" and "SeatId" = any(p_seat_ids)
  ) then
    raise exception 'CONFLICT: Một hoặc nhiều ghế đã hết chỗ.' using errcode = '23505';
  end if;

  v_base := cinebook._showtime_price(v_showtime."Format", v_showtime."StartTimeUtc", v_showtime."BasePrice");

  select coalesce(sum(cinebook._seat_price(v_base, st."Type")), 0) into v_seats_total
  from cinebook."Seats" st
  where st."AuditoriumId" = v_showtime."AuditoriumId" and st."Id" = any(p_seat_ids);

  if p_combos is not null then
    if jsonb_typeof(p_combos) <> 'object' then
      raise exception 'BAD_REQUEST: Danh sách combo không hợp lệ.' using errcode = '22023';
    end if;

    select count(*) into v_combo_req_count from jsonb_each_text(p_combos);
    if v_combo_req_count > 30 then
      raise exception 'BAD_REQUEST: Quá nhiều loại combo trong một đơn.' using errcode = '22023';
    end if;

    if exists (
      select 1 from jsonb_each_text(p_combos) kv
      where kv.value !~ '^[0-9]+$' or (kv.value)::int < 1 or (kv.value)::int > 10
    ) then
      raise exception 'BAD_REQUEST: Số lượng combo phải từ 1 đến 10.' using errcode = '22023';
    end if;

    select count(*), coalesce(sum(c."Price" * (kv.value)::int), 0)
    into v_combo_valid_count, v_combos_total
    from jsonb_each_text(p_combos) kv
    join cinebook."Combos" c on c."Id" = kv.key;

    if v_combo_valid_count <> v_combo_req_count then
      raise exception 'BAD_REQUEST: Có combo không tồn tại.' using errcode = '22023';
    end if;
  end if;

  select "MemberTier" into v_tier from cinebook."Users" where "Id" = v_user_id;
  v_subtotal := v_seats_total + v_combos_total;
  v_total := v_subtotal - cinebook._member_discount(v_subtotal, v_tier);

  v_booking_id := substr(encode(extensions.digest(convert_to(v_user_id || E'\n' || p_hold_id, 'UTF8'), 'sha256'), 'hex'), 1, 32);

  insert into cinebook."Bookings" (
    "Id", "Code", "UserId", "ShowtimeId", "Status", "TotalAmount",
    "IdempotencyKey", "CreatedAtUtc", "ExpiresAtUtc"
  ) values (
    v_booking_id, 'CB' || upper(substr(v_booking_id, 1, 12)),
    v_user_id, p_showtime_id, 'Pending', v_total,
    p_hold_id, now(), v_hold."ExpiresAtUtc"
  );

  insert into cinebook."BookingSeats" ("BookingId", "SeatId", "ShowtimeId", "Price", "IsActive")
  select v_booking_id, st."Id", p_showtime_id, cinebook._seat_price(v_base, st."Type"), false
  from cinebook."Seats" st
  where st."AuditoriumId" = v_showtime."AuditoriumId" and st."Id" = any(p_seat_ids);

  if p_combos is not null and jsonb_typeof(p_combos) = 'object' then
    insert into cinebook."BookingCombos" ("BookingId", "ComboId", "Qty", "UnitPrice")
    select v_booking_id, c."Id", (kv.value)::int, c."Price"
    from jsonb_each_text(p_combos) kv
    join cinebook."Combos" c on c."Id" = kv.key
    where (kv.value)::int between 1 and 10;
  end if;

  return cinebook._booking_json(v_booking_id);
end;
$$;

create or replace function public.cinebook_get_booking(
  p_session_token text,
  p_booking_id text
) returns jsonb
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_user_id text := cinebook._require_session(p_session_token);
begin
  if not exists (select 1 from cinebook."Bookings" where "Id" = p_booking_id and "UserId" = v_user_id) then
    raise exception 'NOT_FOUND: Không tìm thấy đơn đặt vé.' using errcode = 'P0002';
  end if;
  return cinebook._booking_json(p_booking_id);
end;
$$;

create or replace function public.cinebook_confirm_payment(
  p_session_token text,
  p_booking_id text,
  p_method text default 'Momo'
) returns jsonb
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_user_id text := cinebook._require_session(p_session_token);
  v_booking cinebook."Bookings"%rowtype;
  v_showtime cinebook."Showtimes"%rowtype;
begin
  if p_method not in ('Momo', 'ZaloPay', 'VnPay', 'Card') then
    raise exception 'BAD_REQUEST: Phương thức thanh toán không hợp lệ.' using errcode = '22023';
  end if;

  select * into v_booking from cinebook."Bookings" where "Id" = p_booking_id and "UserId" = v_user_id;
  if not found then
    raise exception 'NOT_FOUND: Không tìm thấy đơn đặt vé.' using errcode = 'P0002';
  end if;

  select * into v_showtime from cinebook."Showtimes" where "Id" = v_booking."ShowtimeId" for update;

  if v_booking."Status" = 'Paid' then
    return jsonb_build_object('success', true, 'error', null, 'booking', cinebook._booking_json(p_booking_id));
  end if;

  if v_booking."Status" <> 'Pending' or v_booking."ExpiresAtUtc" <= now() or v_showtime."StartTimeUtc" <= now() then
    raise exception 'CONFLICT: Đơn đặt vé đã hết hạn.' using errcode = '23514';
  end if;

  if not exists (
    select 1 from cinebook."SeatHolds"
    where "HoldId" = v_booking."IdempotencyKey" and "UserId" = v_user_id and "ShowtimeId" = v_booking."ShowtimeId" and "ExpiresAtUtc" > now()
  ) then
    raise exception 'CONFLICT: Lượt giữ ghế đã hết hạn.' using errcode = '23514';
  end if;

  if exists (
    select 1 from cinebook."BookingSeats" bs1
    join cinebook."BookingSeats" bs2 on bs2."ShowtimeId" = bs1."ShowtimeId" and bs2."SeatId" = bs1."SeatId"
    where bs1."BookingId" = p_booking_id and bs2."IsActive" and bs2."BookingId" <> p_booking_id
  ) then
    raise exception 'CONFLICT: Ghế đã được người khác đặt.' using errcode = '23505';
  end if;

  update cinebook."Bookings" set "Status" = 'Paid' where "Id" = p_booking_id;
  update cinebook."BookingSeats" set "IsActive" = true where "BookingId" = p_booking_id;
  delete from cinebook."SeatHolds" where "HoldId" = v_booking."IdempotencyKey" and "UserId" = v_user_id;

  return jsonb_build_object(
    'success', true,
    'error', null,
    'booking', cinebook._booking_json(p_booking_id)
  );
end;
$$;

create or replace function public.cinebook_my_tickets(p_session_token text) returns jsonb
language plpgsql
security definer
set search_path = cinebook, extensions, pg_catalog
as $$
declare
  v_user_id text := cinebook._require_session(p_session_token);
begin
  return coalesce((
    select jsonb_agg(cinebook._booking_json(b."Id") order by b."CreatedAtUtc" desc)
    from cinebook."Bookings" b
    where b."UserId" = v_user_id and b."Status" = 'Paid'
  ), '[]'::jsonb);
end;
$$;

-- 6) Cấp quyền EXECUTE đúng cho anon/authenticated trên các RPC trong public.
grant execute on function public.cinebook_movies() to anon, authenticated;
grant execute on function public.cinebook_brands() to anon, authenticated;
grant execute on function public.cinebook_cinemas() to anon, authenticated;
grant execute on function public.cinebook_nearby_cinemas(double precision, double precision, double precision) to anon, authenticated;
grant execute on function public.cinebook_movies_at_cinema(text) to anon, authenticated;
grant execute on function public.cinebook_showtimes(text, text, date, boolean) to anon, authenticated;
grant execute on function public.cinebook_movie_ids_by_format(text) to anon, authenticated;
grant execute on function public.cinebook_showtime(text) to anon, authenticated;
grant execute on function public.cinebook_seat_map(text) to anon, authenticated;
grant execute on function public.cinebook_combos() to anon, authenticated;
grant execute on function public.cinebook_sign_up(text, text, text, date, text) to anon, authenticated;
grant execute on function public.cinebook_sign_in(text, text) to anon, authenticated;
grant execute on function public.cinebook_me(text) to anon, authenticated;
grant execute on function public.cinebook_sign_out(text) to anon, authenticated;
grant execute on function public.cinebook_get_profile(text) to anon, authenticated;
grant execute on function public.cinebook_save_profile(text, text, text, text, text, text, text, text, date) to anon, authenticated;
grant execute on function public.cinebook_upload_avatar(text, text) to anon, authenticated;
grant execute on function public.cinebook_get_avatar(text) to anon, authenticated;
grant execute on function public.cinebook_get_vouchers(text) to anon, authenticated;
grant execute on function public.cinebook_verify_password(text, text) to anon, authenticated;
grant execute on function public.cinebook_change_password(text, text, text) to anon, authenticated;
grant execute on function public.cinebook_hold_seats(text, text, text[]) to anon, authenticated;
grant execute on function public.cinebook_release_hold(text, text) to anon, authenticated;
grant execute on function public.cinebook_create_booking(text, text, text, text[], jsonb) to anon, authenticated;
grant execute on function public.cinebook_get_booking(text, text) to anon, authenticated;
grant execute on function public.cinebook_confirm_payment(text, text, text) to anon, authenticated;
grant execute on function public.cinebook_my_tickets(text) to anon, authenticated;

commit;

-- Yêu cầu PostgREST nạp lại schema RPC ngay lập tức.
notify pgrst, 'reload schema';
