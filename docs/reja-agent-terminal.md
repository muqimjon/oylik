# Reja: terminal — agentga, teskari import, QR LAN IP, ulanish barqarorligi (Bosqich 4)

Mijoz kuzatuvlari (2026-11-29) va yechim. Egasi: `oy-exe` (Desktop/Data/Agent/Server); `oy` nazorat qiladi, Contracts o'zgarishi faqat `oy` orqali.

## Maqsad

Terminal turgan tarmoqdagi qurilmada **faqat `Oylik.Agent.exe`** turadi — desktop o'rnatish shart emas. Yuz
terminalning o'zida olinadi (terminal menyusi: foydalanuvchi qo'shish + yuz), agent esa terminaldan xodimlarni
**o'qib oladi** va serverga yetkazadi. Desktop asosiy kompyuterda hisob-kitob uchun qoladi.

## 1. Teskari import: terminal → baza

Terminal xotirasida xodim/yuz bor, dasturda yo'q (baza tozalangan, yangi o'rnatma) — hozir qayta tiklash yo'li yo'q.

- `HikTerminalClient`: `ListUsersAsync()` → `UserInfo/Search` (employeeNo, name, faol) + `ListFacedTabelsAsync` (bor).
  Agar `Employee`da yuz rasmi saqlanmasa — rasm olinmaydi, faqat «yuz bor» belgisi.
- `PayrollService.ImportFromTerminalAsync(users)`: employeeNo = tabel raqami. Bazada bor tabel → nom farq qilsa
  tegilmaydi (faqat hisobot); yo'q tabel → yangi xodim (ism terminaldan, hisob usuli default, ochiq oyga avtomat —
  mavjud qoida). Natija: `(Added, Existing, Skipped)` + jurnal yozuvi.
- Agent: terminalga ulanganda va keyin har N daqiqada **avtomatik** import (yangi tabel ko'rinsa → xodim yaratiladi →
  serverga push). Shu bilan «yuz terminalda olinadi» oqimi ishlaydi.
- Desktop: Sozlamalar → Terminal → «Terminaldan xodimlarni olish» tugmasi (qo'lda, natija matni bilan). Agent
  rejimida ham ishlasin (agentga buyruq — mavjud `agent-realtime.txt`/buyruq fayli mexanizmi orqali yoki bazadagi
  «so'rov» yozuvi; eng sodda — desktop o'zi terminalga bir martalik ulanib import qiladi, mutex faqat polling uchun).
- Chegaralar: tabel raqami bo'lmagan/raqam bo'lmagan employeeNo — Skipped; o'chirilgan (IsActive=false) xodim
  tabeli terminalda bo'lsa — qayta faollashtirilmaydi, hisobotda ko'rsatiladi.

## 2. Agentning o'z sozlamalari (desktop shart emas)

Agent — Avalonia (tray). Tray menyusiga «Sozlamalar…» → kichik oyna, 2 bo'lim, matnlar `Strings.cs`dan:

- **Server**: faqat «Mavjud o'rnatmaga ulanish» (JOIN): global URL, lokal URL, Kompyuter ID, 6 xonali kod →
  `JoinAsync` → `SaveServerConnectionAsync` (ApiKey DPAPI, shu user). «Serverga ulash» (yangi ro'yxat) agentda **yo'q** —
  mijozda ikki marta chalkashlik bo'lgan. Holat qatori: ulangan/xato.
- **Terminal**: IP/URL, admin parol, ☑ davomat o'qilsin, ☑ keldi/ketdi tasdiq → «Tekshirish» (deviceInfo) → Saqlash
  (`SaveTerminalSettingsAsync`, parol DPAPI).
- Oyna yopilgach agent darhol yangi sozlama bilan ishlaydi (bazadan o'qish allaqachon 10 s da bor — `Reset`).
- Agent bazasi: `OYLIK_HOME` bo'lmasa `%LOCALAPPDATA%\Oylik` — o'zgarmaydi. Desktop bilan bir mashinada bo'lsa,
  sozlama bitta (bir baza) — ikkala UI ham ko'rsatadi.
- `docs/agent.md` yangilanadi: «faqat agent» o'rnatish qadamlari.

## 3. Telefon QR — localhost emas, LAN IP

`SettingsServerViewModel.ShowQrAsync`: `LocalUrl` hosti `localhost`/`127.0.0.1`/`[::1]` bo'lsa, payloadda uni
kompyuterning LAN IPv4 manziliga almashtir (UP, loopback emas, virtual/Tailscale emas — 192.168/10/172.16 ustun;
bir nechta bo'lsa default-route interfeysi). Oynada ham ko'rsatilsin: «Telefon uchun: http://192.168.1.10:5000».
Bazadagi sozlama o'zgarmaydi (desktop o'zi localhost orqali ishlaydi). Agar LAN IP topilmasa — faqat global.

## 4. Manzillarni saqlashda dastur yopilib qoladi (bug)

`ConnectAsync` → `existing` kalit bor → `SaveServerAddressesAsync` → **`Main.Sync.Reset()` chaqirilmaydi**
(`_connection` eski manzil bilan keshlangan) va hub/pacer qayta ulanmaydi. Yopilib qolish sababini log bilan toping
(`logs/oylik-*.log`, Unhandled/FTL) — ehtimol UI oqimidan tashqarida `ServerMessage`/`IsConnecting` yoki hub
`EnsureAsync` istisnosi. Yechim: saqlashdan keyin `Reset()`; har qanday istisno ushlanib `ServerMessage`ga chiqadi;
dastur **hech qachon** yopilmaydi. Test: manzil o'zgartirib saqlash → oyna ochiq, holat 🟢.

## 5. Har ishga tushirishda «uzilgan», qayta ulash talab qilinadi (bug)

Kuzatilgan sabab (`SyncService.SyncNowAsync`, agent rejimi): `IsConnected = LastSyncAt <= StaleAfter` — agent
to'xtagan/noutbuk uxlagan bo'lsa desktop «ulanmagan» ko'rsatadi va foydalanuvchi qayta «Ulanish» bosadi (bu esa
qayta ro'yxat/manzil saqlash → #4). Yechim:
- Agent rejimida ham desktop **serverdan o'zi ping** (`GetDevicesAsync` yoki `/api/health` + ApiKey) qilib
  ulanganini ko'rsatsin; «sinxron eskirgan» alohida sariq holat bo'lsin, qizil «ulanmagan» emas.
- Ishga tushishda ApiKey bor bo'lsa UI hech qachon «Serverga ulash» (ro'yxat) ko'rinishiga qaytmasin — faqat
  «Qayta urinish». `SecretProtector.Unprotect` null qaytarsa (boshqa Windows user) — aniq xabar: «Kalit shu
  foydalanuvchi uchun emas», ro'yxat formasi emas.
- Avto-reconnect allaqachon bor (`ForeverRetryPolicy`) — ishga tushganda birinchi sinxron 1 s ichida, holat
  «ulanmoqda…» (kulrang), xato bo'lsa 🔴 + sabab.

## Testlar (Oylik.sln, SQLite)

Import (yangi/mavjud/skipped), LAN IP tanlash (loopback/virtual filtr — interfeys ro'yxati mock), `Reset` saqlashdan
keyin, agent rejimida ulanish holati, agent JOIN oynasi VM (server fake). UI matnlari `Strings.cs`da (3 til).

## Bajarish tartibi

#4 va #5 (mijoz hozir azoblanadi) → #3 → #1 → #2. Har bosqichda `dotnet test Oylik.sln` yashil; Contracts o'zgarishi
kerak bo'lsa `oy`ga yozing (hozircha kerak emas: JOIN/Pairing DTO lar mavjud).
