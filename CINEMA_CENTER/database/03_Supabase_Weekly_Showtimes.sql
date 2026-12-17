-- Chạy trong Supabase Dashboard -> SQL Editor (schema cinebook).
-- 1) Tạo hàm cinebook.generate_weekly_showtimes(p_weeks_ahead):
--    - Tạo lịch chiếu đầy đủ từ Thứ 2 đến Chủ Nhật cho TẤT CẢ phim đang chiếu (Status = 'NowShowing')
--      tại toàn bộ rạp & phòng chiếu hiện có trong DB.
--    - Mẫu lịch theo thứ trong tuần (T2..CN) cố định nên lặp lại giống nhau qua các tuần.
--    - Tự dọn suất chiếu tương lai (chưa có vé/giữ chỗ) của phim đã chuyển sang ComingSoon.
-- 2) Chạy ngay để tạo sẵn 4 tuần liên tiếp (T2 -> CN).
-- 3) Bật pg_cron để tự động lặp lại qua các tuần tiếp theo (chạy mỗi ngày 00:05 giờ VN).
-- Script chạy lại nhiều lần vẫn an toàn.

create or replace function cinebook.generate_weekly_showtimes(p_weeks_ahead integer default 4)
returns integer
language plpgsql
security invoker
set search_path = cinebook, pg_catalog
as $$
declare
  v_monday date;
  v_inserted integer := 0;
begin
  -- Thứ 2 của tuần hiện tại theo giờ Việt Nam (UTC+7).
  v_monday := date_trunc('week', (now() at time zone 'Asia/Ho_Chi_Minh')::date)::date;

  -- Dọn suất chiếu tương lai của các phim không còn NowShowing nếu chưa có vé hoặc giữ chỗ.
  delete from cinebook."Showtimes" s
  using cinebook."Movies" m
  where s."MovieId" = m."Id"
    and m."Status" <> 'NowShowing'
    and s."StartTimeUtc" >= now()
    and not exists (select 1 from cinebook."Bookings" b where b."ShowtimeId" = s."Id")
    and not exists (select 1 from cinebook."SeatHolds" h where h."ShowtimeId" = s."Id");

  with
  now_movies as (
    select
      m."Id" as movie_id,
      m."Title" as title,
      greatest(coalesce(m."DurationMinutes", 110), 60) as duration_min,
      (row_number() over (order by length(m."Id"), m."Id") - 1)::int as movie_idx,
      count(*) over ()::int as movie_count
    from cinebook."Movies" m
    where m."Status" = 'NowShowing'
  ),
  rooms as (
    select
      a."Id" as auditorium_id,
      a."CinemaId" as cinema_id,
      (dense_rank() over (order by a."CinemaId") - 1)::int as cinema_idx,
      (row_number() over (partition by a."CinemaId" order by a."Id") - 1)::int as room_idx,
      count(*) over (partition by a."CinemaId")::int as room_count
    from cinebook."Auditoriums" a
  ),
  slots(slot_idx, slot_time) as (
    values
      (0, time '09:30'),
      (1, time '12:30'),
      (2, time '15:30'),
      (3, time '18:30'),
      (4, time '21:30')
  ),
  days as (
    select
      d::date as show_date,
      extract(isodow from d)::int as dow -- 1 = Thứ 2 .. 7 = Chủ Nhật
    from generate_series(
      v_monday,
      v_monday + (greatest(p_weeks_ahead, 1) * 7 - 1),
      interval '1 day'
    ) as d
  ),
  assigned as (
    select
      d.show_date,
      d.dow,
      r.auditorium_id,
      r.cinema_idx,
      r.room_idx,
      sl.slot_idx,
      sl.slot_time,
      nm.movie_id,
      nm.title,
      nm.duration_min,
      nm.movie_idx
    from days d
    cross join rooms r
    cross join slots sl
    join now_movies nm
      on nm.movie_idx = (
        (r.cinema_idx + (d.dow - 1) * 5 + sl.slot_idx * r.room_count + r.room_idx)
        % nm.movie_count
      )
  ),
  candidates as (
    select
      'st|' || a.movie_id || '|' || a.auditorium_id || '|' || to_char(a.show_date, 'YYYYMMDD') || '|s' || a.slot_idx as id,
      a.movie_id,
      a.auditorium_id,
      ((a.show_date + a.slot_time) at time zone 'Asia/Ho_Chi_Minh') as start_utc,
      ((a.show_date + a.slot_time) at time zone 'Asia/Ho_Chi_Minh')
        + make_interval(mins => a.duration_min) as end_utc,
      case ((a.movie_idx + a.slot_idx + a.room_idx) % 10)
        when 0 then 'IMAX'
        when 1 then 'FourDX'
        when 2 then 'ThreeD'
        when 3 then 'ThreeD'
        else 'TwoD'
      end as format,
      case
        when a.title ilike '%LT%' or ((a.movie_idx + a.slot_idx) % 3 = 0) then 'Dubbed'
        else 'Subtitled'
      end as language,
      a.dow
    from assigned a
  ),
  priced as (
    select
      c.id,
      c.movie_id,
      c.auditorium_id,
      c.start_utc,
      c.end_utc,
      c.format,
      c.language,
      (
        case c.format
          when 'IMAX' then 150000
          when 'FourDX' then 170000
          when 'ThreeD' then 120000
          else 85000
        end
        + case when c.dow in (6, 7) then 10000 else 0 end
      )::numeric(18,2) as base_price
    from candidates c
    where not exists (
      select 1
      from cinebook."Showtimes" ex
      where ex."AuditoriumId" = c.auditorium_id
        and ex."StartTimeUtc" < c.end_utc
        and c.start_utc < ex."EndTimeUtc"
    )
  )
  insert into cinebook."Showtimes" (
    "Id", "MovieId", "AuditoriumId", "StartTimeUtc", "EndTimeUtc", "Format", "Language", "BasePrice"
  )
  select
    p.id, p.movie_id, p.auditorium_id, p.start_utc, p.end_utc, p.format, p.language, p.base_price
  from priced p
  on conflict do nothing;

  get diagnostics v_inserted = row_count;
  return v_inserted;
end;
$$;

revoke all on function cinebook.generate_weekly_showtimes(integer) from public;

-- Tạo ngay 4 tuần lịch chiếu đầy đủ từ Thứ 2 đến Chủ Nhật.
select cinebook.generate_weekly_showtimes(4) as inserted_showtimes;

-- Lên lịch tự động lặp lại qua các tuần (00:05 giờ Việt Nam = 17:05 UTC mỗi ngày).
create extension if not exists pg_cron;

select cron.schedule(
  'cinebook-weekly-showtimes',
  '5 17 * * *',
  $$ select cinebook.generate_weekly_showtimes(4); $$
);

-- Kiểm tra kết quả: số suất chiếu sắp tới của từng phim đang chiếu và khoảng ngày T2 -> CN.
select
  m."Id",
  m."Title",
  count(s."Id") as upcoming_showtimes,
  min((s."StartTimeUtc" at time zone 'Asia/Ho_Chi_Minh')::date) as from_date,
  max((s."StartTimeUtc" at time zone 'Asia/Ho_Chi_Minh')::date) as to_date
from cinebook."Movies" m
left join cinebook."Showtimes" s
  on s."MovieId" = m."Id"
  and s."StartTimeUtc" >= date_trunc('week', (now() at time zone 'Asia/Ho_Chi_Minh')::date) at time zone 'Asia/Ho_Chi_Minh'
where m."Status" = 'NowShowing'
group by m."Id", m."Title"
order by length(m."Id"), m."Id";
