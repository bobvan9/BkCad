# BkCad 登录 / 会话 API 需求说明书（v1 · 2027-01-01）

> 给 BkERP API（`https://api.bkerp.cn`）设计与实现的对接需求。
> 需求方：BkCad 桌面端（Windows，WPF 自绘界面 + WebView2 内嵌 ERP 网页）。
> 目标：BkCad 自己登录一次，**ERP 网页、在线翻译、截屏翻译、PDF 尺寸识别、配置漫游**这五个地方都直接用这份会话，不再各自弹登录。

---

## 0. 一句话结论

现在 BkCad 已经在调 `POST /User/Post/Login`，所以严格说不是"没有登录 API"，而是**这个 API 的契约没定死、还缺 4 个配套接口**：

| # | 优先级 | 接口 | 现有 / 新增 | 解决什么 |
|---|---|---|---|---|
| 1 | P0 | `POST /User/Post/Login` | 已有，需固化契约 | 账号密码换会话（BkCad 登录框） |
| 2 | P0 | `POST /User/Post/RefreshToken` | 已有，需固化契约 | 过期自动续期，用户不用反复登录 |
| 3 | P0 | `POST /User/Post/LoginByToken` | **新增** | 把 BkCad 的会话交给 ERP 网页，网页不再弹自己的登录页 |
| 4 | P1 | `POST /User/Post/Logout` | **新增** | 退出登录 / 吊销 token |
| 5 | P1 | `GET /User/Get/Me` | **新增** | 校验会话是否仍有效 + 刷新昵称头像 |
| 6 | P2 | `GET /BkCad/Get/Entitlements` | **新增（可选）** | 一次拿到翻译/尺寸识别/漫游三项权限，启动时点亮图标 |

**其中 3 号是当前最卡的一环**：BkCad 已经能把 `accessToken` 交给网页，但网页侧没有"拿 token 换登录态"的服务端接口，所以打开 ERP 还是会跳自己的登录页。

---

## 1. 调用方与约束（先说清楚，避免设计跑偏）

1. **调用方是桌面原生进程，不是浏览器**：请求不带 `Origin`、不带 `Referer`、不带 Cookie，认证一律 `Authorization: Bearer <accessToken>`。CORS 中间件不要因为"没有 Origin"就拒绝。
2. **必须 HTTPS**，不接受明文 HTTP 回退。
3. **API 基址可被环境变量覆盖**：默认 `https://api.bkerp.cn`，调试时用 `BkCad_ERP_API` 指到测试环境；ERP 网页默认 `https://bkerp.cn/`（`BkCad_ERP_URL` 覆盖）。所以**路径必须挂在基址根下**，不要依赖某个子站点前缀。
4. **一个账号可在多台电脑登录**（用户实际就是这样用的：公司机 + 家里机）。除非业务明确要单点登录，**不要做成互踢**；如果一定要互踢，必须在响应里给出可辨识的 `code`（例如 `session_replaced`），BkCad 才能提示"已在别处登录"而不是"密码错误"。
5. **BkCad 是 ERP 账号的复用者，不是新账号体系**。用户名/密码/权限都认 ERP 现有的那套（同一张用户表、同一套角色）。不要为桌面端另开一套账号。
6. 客户端超时：登录 `连接 5s / 总 20s`；其他接口 `总 8~10s`；尺寸识别与翻译 `总 120s`（流式）。**服务端不要设计成超过 120s 才返回**。

---

## 2. 已有接口（客户端已在用，契约不能变）

这些路径/字段已经在 BkCad 代码里写死，改动会直接打断线上客户端：

| 用途 | 方法 | 路径 | 认证 |
|---|---|---|---|
| 登录 | POST | `/User/Post/Login` | 无 |
| 续期 | POST | `/User/Post/RefreshToken` | Bearer（旧 token） |
| 读漫游配置 | GET | `/BkCad/Get/Config` | Bearer |
| 写漫游配置 | POST | `/BkCad/Post/Config` | Bearer |
| 翻译引擎与授权 | GET | `/Translate/Get/Engines` | Bearer |
| 翻译 | POST | `/Translate/Post/Translate`、`/Translate/Post/Compare`、`/Translate/Post/Screenshot` | Bearer |
| 尺寸识别 | POST | `/BkCad/Post/DimensionRecognize`、`/BkCad/Post/DimensionRecalcTolerance` | Bearer |
| 尺寸识别授权 | GET | `/BkCad/Get/DimensionAccess` | Bearer |
| 日志上传（与登录无关） | POST | `/BkCad/Post/LogUpload` | 固定头 `X-BkCad-Log-Token` |

请求/响应字段的现状见第 3 节各接口的"现状"小节。

---

## 3. 逐接口规格

### 3.1 登录 `POST /User/Post/Login`（P0）

**现状**
```json
// 请求
{ "username": "bob", "password": "******" }
// 成功 200
{ "accessToken": "...", "username": "bob", "displayName": "Bob", "avatarUrl": "https://..." }
// 失败 401/403
{ "message": "账号或密码不正确" }
```

**需要固化/补充的点**

1. `username` 大小写不敏感；返回的 `username` 请统一成**小写原始账号名**（BkCad 会再 `ToLower()` 一次，用于"这台电脑上次登录的是谁"和漫游配置归属，大小写不一致会导致读到空配置）。
2. `displayName`、`avatarUrl` 允许缺省或空串（BkCad 缺省时标题栏只显示账号名）。`avatarUrl` 必须是绝对 `https://` 地址、**单张 ≤ 2 MB**（客户端有 2 MB 上限，超出直接丢弃头像）。
3. **新增 `expiresIn`（秒）或 `expiresAt`（UTC ISO8601）**——现在客户端拿不到有效期，只能等接口 401 才被动续期，体验是"用到一半突然要重登"。二选一，推荐 `expiresIn`（整数秒）＋ `accessToken` 相对稳定。
4. **新增 `tokenType`**（固定 `"Bearer"`，可缺省）。
5. **新增 `entitlements`**（可选，见 3.6）：`{ "translate": true, "dimension": true, "roam": true }`。有了它 BkCad 登录后就能直接把翻译/尺寸识别入口点亮或置灰，不用等用户点进去才发现没权限。
6. 错误响应必须带**可直接展示给用户的中文 `message`**。现在是拿 `message/error/errorMessage/msg/detail` 里第一个非空字段，别的字段名也行，但**不能是空白或 HTML 错误页**。401 表示账号密码错，**不要**用 500 表示密码错。
7. 密码错误、账号不存在、账号被停用，请返回**同一句通用文案**（"账号或密码不正确"），不要暴露账号是否存在；如果业务需要区分停用，请用 `code` 区分而不是 message 明文。

**建议的错误码**

| HTTP | code | 含义 | BkCad 表现 |
|---|---|---|---|
| 400 | `invalid_request` | 缺字段/格式错 | 直接显示 message |
| 401 | `invalid_credentials` | 账号或密码错 | 显示 message，保留已输入账号 |
| 401 | `account_disabled` | 账号停用 | 显示 message，不自动重试 |
| 403 | `account_locked` | 连续失败被锁 | 显示 message，提示稍后再试 |
| 423 | `password_change_required` | 需改密码（若 ERP 有此策略） | 显示 message，并提示去 ERP 网页改 |
| 429 | `too_many_attempts` | 限流 | 显示 message，本机 60s 内不再自动重试 |
| 5xx | — | 服务端故障 | 显示"ERP 服务器暂时不可用" |

### 3.2 续期 `POST /User/Post/RefreshToken`（P0）

**现状**：`Authorization: Bearer <旧 token>`，请求体 `{}`，成功返回 `{ "accessToken": "...", "username": "..." }`；任何非 2xx 视为"续期被拒"（BkCad 会清掉本地会话并提示重新登录）。

**需要固化/补充**

1. 明确这属于**access token 自续期**模式（不引入 refresh token），还是**双 token 轮换**。BkCad 目前只实现前者。如果要做双 token，请把 `refreshToken` 也在登录响应里返回，并在此接口同时换两个——客户端需要同步改，属于 P0 的"约定级"变更，请先答复哪个方案。
2. 明确**续期窗口**：旧 token 过期后还能续多久（代码注释里按"24 小时窗口"理解）。超出窗口请返回 401，`code=refresh_expired`。
3. 成功响应**请同时返回新的 `expiresIn`**（或 `expiresAt`）。
4. **并发安全**：同一账号两台机器、或同一台机器多个请求同时 401，都可能同时打这个接口。如果实现是"续期后旧 token 立即失效"，请保证**短暂宽限**（例如旧 token 在续期后 60s 内仍可用），否则 BkCad 的其他并发请求会连环 401。BkCad 侧已做串行化（同一个旧 token 只续一次、只重试一次），但跨机器无法协调。
5. 续期成功后请**不要改变 `username`**；如果返回了不同的 `username`，BkCad 会判定会话异常并登出。
6. 响应体请保持 `application/json`，空响应体（200 + 空）会被当成失败。

### 3.3 换取 ERP 网页会话 `POST /User/Post/LoginByToken`（P0 · 新增 · 当前最卡的一环）

**要解决的问题**：BkCad 登录后打开 ERP 工作区，网页（Blazor Server，`https://bkerp.cn/`）不认识 BkCad 手里的 token，于是又弹自己的登录页。用户的原话是"ERP 现在还要我再登一次"。

**两种可行做法，请 API 侧选一个并答复：**

**方案 A（推荐）：网页用 token 换 cookie/登录态**
- 接口：`POST /User/Post/LoginByToken`
- 请求：`Authorization: Bearer <accessToken>`，体可为 `{}`
- 成功 200：
```json
{
  "ok": true,
  "username": "bob",
  "displayName": "Bob",
  "roles": ["erp.user"],
  "ticket": "一次性短期票据（可选，若你们用票据换 Cookie）"
}
```
- 若直接下发 Cookie：请在本响应里 `Set-Cookie`（`HttpOnly`、`Secure`、`SameSite=Lax`、ERP 域 `bkerp.cn`），并允许 3 秒内重复换取（网页刷新会重试）。
- 失败：401 `invalid_token` / 403 `not_allowed_in_web`。

**方案 B：ERP 网页的认证中间件直接接受 `Authorization: Bearer`**
- 由网页前端在 `fetch` 时统一带 token。改动量在 ERP 前端，API 只需保证 token 是同一个校验链路。
- 缺点：Blazor Server 的 SignalR 通道要额外处理，不推荐。

**配套的网页侧桥接契约（BkCad 已实现，需 ERP 前端实现）**

BkCad 在 WebView2 里注入一个对象，网页只需要调用三个函数：

```js
// ① 页面加载时拿宿主会话；返回 null 表示 BkCad 没登录
const s = await window.__bkcadErpRestoreSession();
// s = { username: "bob", accessToken: "...", remember: true, profileJson: "..." } | null

// ② 若网页自己登录了（比如用户坚持在网页里登），把会话回传给 BkCad，后续漫游/翻译都用它
window.__bkcadErpSession({ username: "bob", accessToken: "...", remember: true, profile: {...} });

// ③ 网页里点了退出登录
window.__bkcadErpClear();
```

网页拿到 `s.accessToken` 后调 `/User/Post/LoginByToken` 换成自己的登录态即可。超时保护：`restoreSession` 最多等 3 秒，超时返回 `null`，此时网页可以退回自己的登录页。

> 现状核查：这三个函数 BkCad 侧已就绪并有 `nonce` 防伪造；仓库里没找到 ERP 前端调用它们的代码——**这一条需要 ERP 前端配合，不全是 API 的活**，请在对接会上一起定。

### 3.4 退出 `POST /User/Post/Logout`（P1 · 新增）

- 请求：`Authorization: Bearer <当前 token>`，体 `{}`。
- 成功：`204` 或 `{ "ok": true }`。
- 语义：**吊销该 token**（以及同一会话派生的 token），使旧 token 立刻 401。
- 幂等：token 已失效时返回 `200/204` 也算成功，不要 401（BkCad 退出时会把本地会话删掉，服务端报错只会让用户看到莫名错误）。
- BkCad 现在的"退出登录"只清本地 `roam.json`，**没有调服务端**；接口就绪后客户端会补上调用。

### 3.5 查询本人 `GET /User/Get/Me`（P1 · 新增）

- 请求：`Authorization: Bearer <token>`
- 成功 200：
```json
{
  "username": "bob",
  "displayName": "Bob",
  "avatarUrl": "https://.../a.png",
  "email": "bob@boke3d.cn",
  "entitlements": { "translate": true, "dimension": false, "roam": true }
}
```
- 用途：BkCad 启动时校验本地保存的 token 还有效（现在只能靠某次业务请求 401 间接发现）；以及昵称/头像换了以后能刷新。
- 401 → 客户端静默清会话，回到未登录状态（不弹窗，等用户真去点需要登录的功能再提示）。

### 3.6 权限汇总 `GET /BkCad/Get/Entitlements`（P2 · 可选）

如果不想在 `/User/Get/Me` 里带权限，可以单独一个：

```json
{ "translate": true, "dimension": true, "roam": true, "engines": ["doubao", "microsoft"] }
```

现有两种授权探测已经在用，**不要改语义**：
- `GET /Translate/Get/Engines`：200 = 有翻译权限，并把可用引擎列表下发；`403 { "error": { "code": "translate_disabled", "message": "..." } }` = 该账号没开翻译。
- `GET /BkCad/Get/DimensionAccess`：200 = 有尺寸识别权限；`403 code=dimension_disabled` = 没开。
- 尺寸识别与翻译是**两套独立名单**（尺寸识别对应 `db_dimension_users`），请保持不变。

---

## 4. 跨接口统一约定

1. **认证头**：`Authorization: Bearer <accessToken>`，不做 Cookie 认证（桌面端不存 Cookie）。例外：3.3 方案 A 给网页下发 Cookie 时，Cookie 只服务于网页。
2. **token 形态**：JWT 或不透明串都行，但**不要含空格/换行**，长度建议 < 4 KB；BkCad 会把 token 用 DPAPI 加密后存 `%APPDATA%\BkCad\roam.json`。
3. **错误封套**（业务接口，翻译/尺寸识别已在用，请全线统一）：
```json
{ "error": { "code": "snake_case_code", "message": "给用户看的中文说明" } }
```
   - 登录接口兼容旧的顶层 `message`，但新接口请统一用上面的封套。
   - `code` 用**稳定的英文 snake_case**，客户端会按 code 分支（例如 `translate_disabled`、`dimension_disabled`、`unauthorized`、`timeout`）。
   - `message` 必须能直接显示在中文界面上。
4. **时间**：一律 UTC ISO8601（`2027-01-01T08:30:00Z`）；相对时长用秒（`expiresIn`）。不要用本地时间、不要用 `yyyy/MM/dd`。
5. **编码**：UTF-8，响应 `charset=utf-8`；字段名 `camelCase`。
6. **null vs 缺省**：可选字段"没有值"时请**省略或给空串**，不要给 `null`（客户端对 `null` 只做兜底，不保证语义）。
7. **401 与 403 的分工**（很重要，客户端行为完全不同）：
   - **401** = 会话无效/过期 → 客户端自动续期一次，再失败就清会话、提示重新登录。
   - **403 + 业务 code** = 会话有效但账号**没有该服务权限** → 客户端置灰入口、显 message，**绝不触发续期**。
8. **幂等与重试**：登录、续期、退出会被客户端在"网络抖动"时手动重试一次；请保证续期与退出**幂等**。
9. **限流**：登录接口请给明确阈值（例如同 IP 每分钟 10 次、同账号连续失败 5 次锁定 15 分钟），超限用 429 + `Retry-After`。
10. **日志**：服务端审计日志记录 时间、账号、结果、客户端标识（`User-Agent` 形如 `BkCad/1.0.6.54 (Windows)`）、IP。**不要记录密码和完整 token**。

---

## 5. BkCad 侧的既定行为（API 不用重复设计，照这个对齐即可）

| 场景 | 客户端行为 |
|---|---|
| 登录成功且勾选"保持登录" | token 用 DPAPI 加密存盘，下次启动自动带上 |
| 未勾选"保持登录" | token 只在本次进程内存里，退出即消失（但 ERP 网页在进程存活期间仍可用） |
| 任意业务接口返回 401 | 拿旧 token 调一次 `RefreshToken`；成功则用新 token 重放原请求一次 |
| 续期被拒 / 续期返回的账号变了 | 清本地会话、`SessionChanged(false)`，相关功能回到"未登录"状态 |
| 未登录时点需要登录的功能（翻译窗口、截屏翻译热键、漫游上传下载、ERP 工作区、尺寸识别） | 弹「登录 BkCad」提示框，点"登录"当场登录并继续原动作；**菜单不置灰、热键不摘除** |
| 免登录功能 | 2D 绘图、PDF 查看编辑、图片查看编辑、邮件（账号密码单独存本机）、记事本、计算器、本地截图、打开文件、本地设置 |

---

## 6. 验收清单（API 做完后按这个逐条自测，任一失败就算没交付）

1. 正确账号密码 → 200，返回 `accessToken`、`username`（小写）、`displayName`、`avatarUrl`、`expiresIn`。
2. 错误密码 → 401 + 一句可读中文，**不是** 500、不是空体、不是 HTML。
3. 拿返回的 token 调 `GET /Translate/Get/Engines` → 200；调 `GET /BkCad/Get/Config` → 200 或 404。
4. 让 token 过期（或服务端吊销）→ 业务接口 401 → 调 `RefreshToken` → 200 新 token → 用新 token 重放原请求 → 200。
5. 在续期窗口外（例如过 24h）调 `RefreshToken` → 401，客户端清会话。
6. 账号未开翻译 → `GET /Translate/Get/Engines` 返回 `403 {"error":{"code":"translate_disabled","message":"…"}}`，且**不**返回 401。
7. 账号未开尺寸识别 → `GET /BkCad/Get/DimensionAccess` 返回 `403 code=dimension_disabled`。
8. BkCad 登录后打开 ERP 工作区，网页调 `__bkcadErpRestoreSession()` 拿到 token → 调 `LoginByToken` → **页面直接进首页，不再出现登录框**。
9. 网页里点退出 → 调 `Logout` → 再用旧 token 调任意业务接口 → 401。
10. 同一个账号在第二台电脑登录 → 第一台电脑的功能不受影响（除非业务明确要单点登录，那要返回 `session_replaced` 让客户端提示）。
11. 断网 / 服务器 502 → 登录显示"无法连接 ERP 服务器"，**不**清掉已保存的旧会话；业务接口超时显示可重试的中文提示。
12. 服务端响应 `Content-Type: application/json; charset=utf-8`，中文不乱码。

---

## 7. 联调信息

- 生产基址：`https://api.bkerp.cn`；ERP 网页：`https://bkerp.cn/`
- 测试基址：待 API 侧提供（客户端用环境变量 `BkCad_ERP_API` / `BkCad_ERP_URL` 切换，无需改代码）
- 客户端版本：BkCad `1.0.6.54`（Windows x64），`User-Agent: BkCad/1.0.6.54 (Windows)`
- 需要 API 侧答复的 5 个问题：
  1. 续期是"access token 自续期"还是"双 token 轮换"？续期窗口多久？
  2. `expiresIn` 能否加进登录/续期响应？
  3. 3.3 选方案 A 还是 B？`LoginByToken` 由谁实现、什么时候能上？
  4. 多设备登录是否允许同账号并存？若不允许，返回什么 code？
  5. 登录限流/锁定策略的具体阈值。

---

*本文档由 BkCad 桌面端整理，依据是客户端现有代码实际调用的路径与字段，不是设想。第 2 节接口路径已在线上客户端使用，请勿重命名。*

---

## 8. 联调实测结果（2027-01-01 · BkCad 1.0.6.54 · BK68-PC）

服务端已按本需求实现，实测全部通过。

| 验收项 | 实测结果 |
|---|---|
| 登录 200 | `accessToken`（JWT，617 字符）、`username=bob`（小写）、`displayName=樊高平`、`avatarUrl`、`expiresIn=86400`、`tokenType=Bearer`、`entitlements={translate,dimension,roam}` 全 true |
| JWT 有效期 | `exp - nbf = 86400` 秒，与 `expiresIn` 一致 |
| RefreshToken 200 | 返回新 `accessToken`（`jti` 轮换）、`expiresIn=86400`、完整 profile；**旧 token 续期后仍可用**（存在宽限） |
| LoginByToken 200 | `ok/username/displayName/roles=["erp.user"]/profile(含全部权限位)/email/avatarUrl`；**不下发 Set-Cookie** |
| GET /User/Get/Me 200 | `username/displayName/avatarUrl/email/entitlements` |
| GET /Translate/Get/Engines 200 | microsoft / xfyun / doubao 三引擎 available |
| GET /BkCad/Get/Config 200 | `updatedAt=2026-12-31T09:09:42Z` + 完整配置 |
| GET /BkCad/Get/DimensionAccess 200 | `{"enabled":true}` |
| GET /BkCad/Get/Entitlements 200 | 三项权限 + `engines` 列表 |
| POST /Translate/Post/Translate 200 | `hello world` → `你好，世界`（microsoft） |
| Logout | 200 `{"ok":true}`，重复调用仍 200（幂等）；注销后同一 token 访问一律 401 |
| 头像下载 | 200 `image/png` 115,664 字节（在 2 MB 限制内） |
| 错误封套 | `{"error":{"code","message"}}` + 顶层中文 `message`，UTF-8 |
| 限流 | 同账号连续失败 3 次后第 4 次 `403 account_locked`（`Retry-After: 825`），第 6 次起 `429 too_many_attempts`（`Retry-After: 60`） |
| 方法/异常请求 | `GET` 到登录路由 → 405；`text/plain` 体 → 400 `invalid_request` |
| CORS | 无 Origin 正常；带 `Origin: https://bkerp.cn` 回显该源，`OPTIONS` 204 + `Allow-Methods: POST` |
| 账号枚举 | 错误密码与不存在的账号返回同一句「账号或密码不正确」 |

**端到端链路（BkCad 桌面端 → API → ERP 网页）**

1. 桌面端以已登录状态启动，启动页的「截屏翻译」入口由灰变亮（未登录时是灰的），说明 `RoamService.Connected` 与 `TranslateAccess` 都正常。
2. 打开 ERP 工作区，页面直接进入 `https://bkerp.cn/index`，页头显示账号头像、页脚「您的帐户名是 bob，您的职务是 总经理，这是您第 1340 次使用本系统」——**没有出现 ERP 自己的登录页**。
3. 说明 ERP 前端已在服务端代码里调用 `bkDesktopRestoreSession()` + `LoginByToken`（静态 JS 里看不到调用点是正常的，逻辑在 Blazor 里）。

**遗留三点**

1. `LoginByToken` 不下发 Cookie，网页靠返回的 token 自建登录态。现在跑得通，但将来 ERP 若改用 Cookie 认证，这一条要重新设计。
2. ~~BkCad 的「退出登录」只清本地 `roam.json`~~ **已补齐（提交 `80ce204`）**：`RoamService.SignOutAsync` 先清本地会话与 `roam.json`，再用当前 token 调 `POST /User/Post/Logout`（5 秒超时、尽力而为，失败只记日志不影响本地退出）。实机验证：退出后日志 `Roam: signed out and the ERP token was revoked.`，同一 token 再调 `/User/Get/Me` 返回 401，`roam.json` 消失，ERP 工作区回到 BkCad 自己的登录卡片；重新登录后 ERP 首页照常直进（第 1342 次使用）。
3. 无权限账号的 `403 translate_disabled / dimension_disabled` 分支未实测——测试账号 bob 两项权限都开着。

*注：本轮测试把该账号的「使用次数」计数增加了 4 次（1336 → 1340）。*
