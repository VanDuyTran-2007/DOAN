-- Chạy trong Supabase Dashboard -> SQL Editor. Chạy lại nhiều lần vẫn an toàn.
-- 1) Tạo bảng thể loại / diễn viên (đúng migration 20261203093024_MovieDetails).
-- 2) Nhập thể loại cho m01 - m24 và diễn viên cho m13 - m24
--    (m01 - m12 chưa có diễn viên trong DB thì API dùng dữ liệu mẫu trong code).
-- 3) Chuyển m01 - m13 sang ComingSoon.

begin;

create table if not exists cinebook."Genres" (
  "Name" character varying(100) not null,
  constraint "PK_Genres" primary key ("Name")
);

create table if not exists cinebook."MovieGenres" (
  "MovieId" character varying(128) not null,
  "Genre"   character varying(100) not null,
  constraint "PK_MovieGenres" primary key ("MovieId", "Genre"),
  constraint "FK_MovieGenres_Genres_Genre" foreign key ("Genre")
    references cinebook."Genres" ("Name") on delete cascade,
  constraint "FK_MovieGenres_Movies_MovieId" foreign key ("MovieId")
    references cinebook."Movies" ("Id") on delete cascade
);
create index if not exists "IX_MovieGenres_Genre" on cinebook."MovieGenres" ("Genre");

create table if not exists cinebook."MovieCast" (
  "MovieId"   character varying(128) not null,
  "ActorName" character varying(200) not null,
  "SortOrder" integer not null,
  constraint "PK_MovieCast" primary key ("MovieId", "ActorName"),
  constraint "FK_MovieCast_Movies_MovieId" foreign key ("MovieId")
    references cinebook."Movies" ("Id") on delete cascade
);

-- Bảng nằm trong schema backend: bật RLS, không mở cho anon/authenticated.
alter table cinebook."Genres" enable row level security;
alter table cinebook."MovieGenres" enable row level security;
alter table cinebook."MovieCast" enable row level security;

-- Đánh dấu migration đã áp dụng để EF không tạo lại bảng.
insert into cinebook."__EFMigrationsHistory" ("MigrationId", "ProductVersion")
values ('20261203093024_MovieDetails', '10.0.15')
on conflict do nothing;

-- Thể loại
with data("MovieId", "Genre") as (values
  ('m01','Hành động'), ('m01','Hình sự'),
  ('m02','Kinh dị'),
  ('m03','Hoạt hình'), ('m03','Phiêu lưu'),
  ('m04','Tình cảm'), ('m04','Hài'),
  ('m05','Hành động'), ('m05','Giả tưởng'),
  ('m06','Hình sự'), ('m06','Kinh dị'),
  ('m07','Hoạt hình'), ('m07','Gia đình'),
  ('m08','Hành động'), ('m08','Thể thao'),
  ('m09','Giả tưởng'), ('m09','Phiêu lưu'),
  ('m10','Hài'), ('m10','Tình cảm'),
  ('m11','Kinh dị'), ('m11','Hồi hộp'),
  ('m12','Hoạt hình'), ('m12','Hài'),
  ('m13','Hài'), ('m13','Gia đình'), ('m13','Tâm lý'),
  ('m14','Tình cảm'), ('m14','Hài'),
  ('m15','Hoạt hình'), ('m15','Giả tưởng'), ('m15','Gia đình'), ('m15','Phiêu lưu'),
  ('m16','Hoạt hình'), ('m16','Hài'), ('m16','Phiêu lưu'),
  ('m17','Hoạt hình'), ('m17','Gia đình'), ('m17','Phiêu lưu'),
  ('m18','Hoạt hình'), ('m18','Bí ẩn'), ('m18','Hồi hộp'),
  ('m19','Hoạt hình'), ('m19','Phiêu lưu'), ('m19','Gia đình'),
  ('m20','Kinh dị'),
  ('m21','Hành động'), ('m21','Khoa học viễn tưởng'), ('m21','Siêu anh hùng'),
  ('m22','Hoạt hình'), ('m22','Giả tưởng'), ('m22','Phiêu lưu'),
  ('m23','Hành động'), ('m23','Phiêu lưu'), ('m23','Hài'),
  ('m24','Hoạt hình'), ('m24','Hài'), ('m24','Gia đình')
), genres as (
  insert into cinebook."Genres" ("Name")
  select distinct "Genre" from data
  on conflict do nothing
)
insert into cinebook."MovieGenres" ("MovieId", "Genre")
select d."MovieId", d."Genre" from data d
join cinebook."Movies" m on m."Id" = d."MovieId"
on conflict do nothing;

-- Diễn viên / lồng tiếng
insert into cinebook."MovieCast" ("MovieId", "ActorName", "SortOrder")
select d."MovieId", d."ActorName", d."SortOrder" from (values
  ('m01','Lâm Vỹ',1), ('m01','Ngọc Hân',2), ('m01','Quốc Bảo',3),
  ('m02','Thanh Mai',1), ('m02','Đức Anh',2),
  ('m03','Bé Na (lồng tiếng)',1), ('m03','Hoàng Long (lồng tiếng)',2),
  ('m04','Khánh Linh',1), ('m04','Gia Huy',2),
  ('m05','Hải Đăng',1), ('m05','Bích Phương',2), ('m05','Minh Tâm',3),
  ('m06','Thu Trang',1), ('m06','Tiến Luật',2),
  ('m07','Lồng tiếng: Ngọc Lan',1),
  ('m08','Tuấn Kiệt',1), ('m08','Mỹ Duyên',2),
  ('m09','Hà Anh',1), ('m09','Văn Toàn',2),
  ('m10','Trúc Anh',1), ('m10','Khôi Nguyên',2),
  ('m11','Lan Phương',1), ('m11','Quang Huy',2),
  ('m12','Lồng tiếng: Bảo Nam',1),
  ('m13','Tuấn Trần',1), ('m13','Ma Ran Đô',2), ('m13','Lương Thế Thành',3), ('m13','Sally Hồng Anh',4), ('m13','Khuyến Dương',5),
  ('m14','Thúy Ngân',1), ('m14','Steven Nguyễn',2), ('m14','Ngô Kiến Huy',3), ('m14','Otis',4),
  ('m15','Hailee Steinfeld',1), ('m15','Rashida Jones',2), ('m15','Jodie Foster',3), ('m15','Walton Goggins',4),
  ('m16','Nguyễn Anh Tú',1), ('m16','Nguyễn Đình Thanh Tâm',2), ('m16','Trần Khánh Hoàng',3),
  ('m17','Lee Sun',1), ('m17','Ham Su-jeong',2),
  ('m18','Minami Takayama',1), ('m18','Wakana Yamazaki',2), ('m18','Rikiya Koyama',3), ('m18','Akemi Okamura',4),
  ('m19','Sergey Burunov',1), ('m19','Timofei Tribuntsev',2), ('m19','Regina Todorenko',3),
  ('m20','Zinzeer Satida Sripromma',1), ('m20','P Ekkapop Tata',2), ('m20','Ryu Ingkarat Damrongsakkul',3),
  ('m21','Ryutaro Imai',1), ('m21','Kohei Nagata',2), ('m21','Maho Horiguchi',3), ('m21','Yuki Furukawa',4),
  ('m22','Peyton Elizabeth Lee',1), ('m22','Jacob Tremblay',2), ('m22','Carey Mulligan',3), ('m22','Mahershala Ali',4), ('m22','Angela Bassett',5),
  ('m23','Dwayne Johnson',1), ('m23','Jack Black',2), ('m23','Kevin Hart',3), ('m23','Karen Gillan',4),
  ('m24','Jason Sudeikis',1), ('m24','Josh Gad',2), ('m24','Rachel Bloom',3), ('m24','Danny McBride',4)
) as d("MovieId", "ActorName", "SortOrder")
join cinebook."Movies" m on m."Id" = d."MovieId"
on conflict do nothing;

update cinebook."Movies"
set "Status" = 'ComingSoon'
where "Id" in ('m01','m02','m03','m04','m05','m06','m07','m08','m09','m10','m11','m12','m13');

commit;

-- Kiểm tra kết quả
select m."Id", m."Title", m."Status",
       (select string_agg(g."Genre", ', ' order by g."Genre") from cinebook."MovieGenres" g where g."MovieId" = m."Id") as genres,
       (select string_agg(c."ActorName", ', ' order by c."SortOrder") from cinebook."MovieCast" c where c."MovieId" = m."Id") as "cast"
from cinebook."Movies" m
order by m."Id";
