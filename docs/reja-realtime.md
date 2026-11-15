# Bosqich 4 — Real-time sinxron (SignalR + adaptiv polling)

## Maqsad
Agent/desktop serverdagi o'zgarishlarni **real-time** olsin. Asosiy kanal — **SignalR**; u yo'q bo'lsa
**adaptiv polling** o'rnini bosadi. Server mijoz kompyuterida (tunnel orqali global) — ba'zan o'chiq/internetsiz
bo'lishi mumkin; qaytganda aloqa **avtomatik tiklanadi**.

## Asosiy tamoyil — "nudge-then-sync"
SignalR orqali **ma'lumot tashilmaydi** — faqat **"o'zgarish bor" turtkisi** (`SyncNudge`). Haqiqiy ma'lumot
hozirgi **HTTP kursor-sinxron** (`ServerSync.RunAsync`, `src/Oylik.Data/Sync`) orqali ko'chadi.
- Bitta ishonchli ma'lumot yo'li (HTTP sync) qoladi; SignalR va polling faqat uni **ishga tushiradi**.
- **Durablik transportda emas** — local-first + kursor (`LastEventSeq`, `EmployeesSyncedAt`, `PendingPushEvents`).
  Server o'chiq bo'lsa voqealar lokal bazada kutadi, qaytganda ketadi. SignalR/polling faqat **kechikishga** ta'sir qiladi.

## Holat mantig'i (adaptiv)
| Holat | Polling |
|-------|---------|
| SignalR ulangan | sekin "xavfsizlik" ritmi (masalan 5 daq) yoki o'chiq |
| SignalR uzilgan | sozlamadagi interval (masalan 30 s) — sinxron + "server qaytdimi" probe |
| Polling javob oldi | SignalR qayta ulanadi → polling yana uyquga |

## "Server qaytganini qanday bilamiz?"
1. **SignalR avto-reconnect (asosiy)** — `HubConnection` cheksiz, backoff bilan qayta urinadi. Server qaytsa o'zi ulanadi.
   (Standart `WithAutomaticReconnect` ~1 daq da to'xtaydi — bizda **cheksiz** `IRetryPolicy`.)
2. **Polling probe (zaxira)** — SignalR uzilganda HTTP so'rov muvaffaqiyatli bo'lsa = server qaytdi → SignalR'ni qayta ulash + to'liq sinxron.
3. Har (re)connect → **to'liq catch-up sinxron** (kursor bo'yicha, o'chiq paytdagini oladi).

## Contracts (BAJARILDI — `oy`, `src/Oylik.Contracts/Dtos.cs`)
- `Api.Routes.SyncHub = "/hubs/sync"`.
- `enum SyncTopic { All, Events, Employees, Devices }`.
- `record SyncNudge(SyncTopic Topic, long? Seq = null)`.
- `static SyncHubMethods { const Nudge = "Nudge" }` — server → klient metod nomi.

## Server (`src/Oylik.Server`) — oy-exe
- SignalR qo'shish (`AddSignalR`), `SyncHub : Hub` ni `Api.Routes.SyncHub` ga map qilish.
- **Auth**: klient ApiKey'ni `access_token` query bilan beradi; hub ulanishida ApiKey → `InstallationId` (ApiKeys jadvali),
  ulanishni `Groups.AddToGroupAsync(installationId)` ga qo'shish. Noto'g'ri kalit → ulanish rad.
- **Broadcast**: o'zgarish bo'lgan endpointlardan keyin tegishli o'rnatma guruhiga `Nudge` yuborish:
  - `POST /api/attendance/events` (+void) → `SyncNudge(Events, lastSeq)`.
  - `PUT /api/employees` / join → `SyncNudge(Employees)`.
  - qurilma bog'lash/uzish → `SyncNudge(Devices)`.
  - Guruh = InstallationId (barcha saytlar/zavodlar bitta o'rnatmada — Bosqich 3).
- Hub'ni `IHubContext<SyncHub>` orqali endpointlardan chaqirish. Nudge **best-effort** — hub xatosi so'rovni buzmasin.
- Tunnel (Cloudflare) WebSocket'ni qo'llaydi; `ForwardedHeaders` allaqachon bor.

## Agent/Data (`src/Oylik.Data/Sync`, `src/Oylik.Agent`) — oy-exe
- `HubConnection` (`Microsoft.AspNetCore.SignalR.Client`), `access_token` = ApiKey, cheksiz reconnect.
- `On<SyncNudge>(Nudge)` → darhol `ServerSync.RunAsync` (debounce bilan — ketma-ket turtkilar bitta sinxron).
- `Reconnected`/`Closed` hodisalari → reconnect'da to'liq sinxron; yopilganda polling'ni faollashtirish.
- **Adaptiv polling**: taymer — SignalR ulangan bo'lsa sekin yoki o'chiq, uzilgan bo'lsa `PollingIntervalSeconds`.
  Polling muvaffaqiyatli bo'lса (uzilgan holatda) → hub reconnect'ni turtish.
- Desktop va agent bir xil mantiq (ikkalasi sync qiladi); agent fon'da, desktop ochiqda.
- Holat: 🟢 ulangan (real-time) / 🟡 polling / 🔴 oflayn — statusга chiqadi.

## Sozlamalar (`AppSettings` + Desktop Sozlamalar → Server) — oy-exe
- `RealtimeEnabled` (default true) — SignalR yoqilganmi.
- `PollingEnabled` (default true) — zaxira polling.
- `PollingIntervalSeconds` (default 30, min 5, maks masalan 3600).
- (ixtiyoriy) `PollingOnlyWhenDisconnected` (default true) — SignalR ulanganda polling to'xtaydi.
- UI: checkbox'lar + interval kiritish + real-time holat ko'rsatkichi.
- Bu maydonlar migratsiya talab qiladi (`src/Oylik.Data` — AppSettings).

## Testlar — oy-exe
- Server: hub guruhiga nudge yuborilishi (o'zgarishda), noto'g'ri kalit rad etilishi.
- Data: nudge → sinxron chaqirilishi; reconnect → catch-up; adaptiv polling holat o'tishlari (SignalR up/down).
- Barcha mavjud testlar yashil qolsin.

## Ketma-ketlik
1. Contracts (oy) — ✅ BAJARILDI.
2. Server hub + broadcast (oy-exe).
3. Data/agent hub klient + adaptiv polling (oy-exe).
4. Desktop sozlamalar + holat (oy-exe).
(Avval 2 desktop bug — combobox, summa — tugagach shu boshlanadi.)
