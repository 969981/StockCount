---
title: "StockCount PDA · MAUI Android 开发"
aliases: ["StockCount Pad", "StockCount MAUI Android"]
tags: [StockCount, Android, PDA, MAUI, Build]
status: active
---

# StockCount.Pad · Android (.NET MAUI 10)

> 2026-11-23：根据已确认的 HTML 原型，已提交四页 MAUI XAML UI、真实 API 接入、受保护草稿恢复、扫码队列和非阻塞成功提示（2026-11-25 调整为400ms）。**尚未取得真实 MAUI Android 构建成功、实机扫码或 ERP XTEST/COB 联调结果，不能宣称 APK 已成功发布。**

**构建核实（2026-11-23）**：[GitHub Actions #46](https://github.com/969981/StockCount/actions/runs/45110321348) **成功**：MAUI Android Debug APK 编译和 APK 生成检查通过、29 项 Core 单测通过。发布到 GitHub Releases 的带版本名 APK 将由 [统一发布流水线](../../.github/workflows/publish-stockcount.yml) 负责，只上传 `*-Signed.apk`，不会发布未签名同名文件。海康真机/SQL Server 现场验收仍待完成。

## Debug / Release 双版 APK

- Debug：用于扫码联调的调试签名包。`Release`：使用单独的长期 keystore 正式签名，不预置调试手动输入框。
- [Android Release 签名与构建指南](../../docs/ANDROID_RELEASE_SIGNING.md)。
- Release 只有四个 Actions Secrets 配齐并经正式 JKS 签名后才有可安装工件；签名不一致不可直接从 Debug 升级，不能自动卸载并清空待确认草稿。

## 本地编译和海康 PDA ADB 安装

- 使用 [本地 PowerShell 操作手册](../../docs/LOCAL_BUILD_DEPLOY.md) 与 `scripts/build-local.ps1 -Target Android` 编译带 Debug 签名的安装 APK。
- 使用 `scripts/deploy-local.ps1 -Target Android -PackagePath <APK实际路径> -DeviceSerial <adb序列号>` 安装到已授权的 Android PDA；发生签名不一致时不会自动卸载或删除 SecureStorage。
- `scripts/package-source.ps1` 打包的是整个仓库源代码而不是已编译 APK，产物在 `dist/source/`。
## APK UI 设计与实施

- [工业 PDA UI 与扫码交互设计规范](../../docs/pda/PDA-UI-UX-设计规范与交互状态.md)：页面层级、竖屏线框、视觉 Token、Scan UI 状态、数量/提交反馈以及弱网恢复。
- [可执行的 MAUI UI 改造任务与验收矩阵](../../docs/pda/PDA-UI-开发任务与验收.md)：P0/P1 开发拆分、API依赖、交互测试用例。
- **本轮已按确认的 HTML 原型重构**：盘点单卡片、扫码状态、顶部环境标识、固定数量/提交、只读历史和设置；成功确认后立即清箱并显示400ms非阻塞 Toast；扫码中使用有界队列和忙碌反馈；原 UUID/草稿在 POST 前加密保存。源码已提交，效果仍需编译与真机视觉验收。

Visual Studio 2026 请打开根目录 `StockCount.slnx`（不是后端专用的 `StockCount.Backend.slnx`），右键 `StockCount.Pad` 设置为启动项目并选择 Android 真机/模拟器。安装 MAUI Android workload 后才可编译；详见 [VS HTTP + 双 UI 调试指南](../../docs/VISUAL_STUDIO_HTTP_DEBUG.md)。

启动器图标已改为库存扫码终端 SVG（`Resources/AppIcon/appicon.svg`），
在 `StockCount.Pad.csproj` 的 `MauiIcon` 通过 MAUI Resizetizer 自动生成不同 Android 分辨率；
无需逐个手动替换 mipmap。源图与矢量预设见 [品牌图标](../../assets/branding/README.md)。

## Windows 构建

1. 安装 .NET 10 SDK、Android SDK、MAUI Android workload 和 adb。
2. 在仓库根目录：

```powershell
dotnet workload install maui-android
dotnet restore src/StockCount.Pad/StockCount.Pad.csproj
dotnet build src/StockCount.Pad/StockCount.Pad.csproj -f net10.0-android -c Debug -p:AndroidPackageFormat=apk -p:EmbedAssembliesIntoApk=true
```

仓库 CI：[PDA Android Build](../../.github/workflows/pda-android-build.yml)。成功时上传 **StockCount-PDA-Android-Debug-APK** 工件（用于设备调试，非生产正式签名发行版）。实际成功状态需到 GitHub Actions 页面核验；正式发行签名证书由企业保管，不上传公开仓库。

## 已有页面

- `CountListPage`：可分页的全部已有盘点单列表，支持服务端搜索，不按状态隐藏单据。
- `CountingPage`：按 HTML 原型改成三段 Grid，底部固定数量与提交；扫码确认后展示只读箱信息；确认成功后立即清箱并显示400ms灰色半透明 Toast，不清单号/名称/库位；支持草稿防覆盖、未确认结果查询/同UUID重试。
- `HistoryPage`：通过 `GET /api/v1/inventory-counts/{countNumber}/items` 读取真实已盘记录、分页、只读，不使用演示假数据。
- `SettingsPage`：原型式连接卡片与 Test/Production 切换；正式帐套首次切换确认；存在未确认提交时阻止变更环境/服务器/密钥，设备密钥保存在 SecureStorage。
- `Platforms/Android/MainActivity.cs`：前台动态注册扫描广播，默认 Action 为 `com.service.scanner.data`、Extra 为 `ScanCode`。**现在可在 APK「设置 → 硬件扫码诊断」修改这两个参数并立即生效**，无需重新编译；具体取值必须通过真实海康 PDA 的 SDK/设备广播测试核验。

Debug 与 Release 的盘点页面均不显示模拟扫码入口，盘点库位只能由扫描服务事件写入。返回列表和选择单据时重新查询服务端授权状态。页面实际扫码状态由 Core 的 `CountScanWorkflow` 控制，纯 .NET 单测覆盖重复箱不填充、数量必填、状态未知保留 UUID、成功后清箱不清库位。

## 与 API 对接

新安装默认 API 地址 `http://192.168.12.87:5080`，默认正式 Production/COB；现有已保存地址与帐套保持不变。客户端默认帐套不改变服务端授权。设备也可从 Windows 管理器获取其他局域网地址（输入 IP:端口自动补全 HTTP）。Avalonia 开启局域网免密时无需 Key；旧版 Tauri 或密钥模式可展开可选密钥设置：

设置中的测试连接可直接测试当前未保存的输入，依次检查 TCP、必要时 ICMP Ping、StockCount API 身份、设备访问权限及 SQL Server SELECT 1；显示中文故障分类、耗时与诊断编号，供后台 SQLite 日志对照。不执行写入、不保存设置。

完整步骤：[Windows + PDA 局域网 HTTP 联调指南](../../docs/HTTP_LAN_DEBUG.md)。Android 允许内网 HTTP 明文传输，但客户端拒绝向公网地址发起 HTTP 请求；请不要暴露 5080 到公网。

- 请求头 `X-StockCount-Environment` 只能使用 `Test` 或 `Production`。
- 请求头 `X-StockCount-Device-Key` 存储于 MAUI SecureStorage；切换测试/正式环境需重新选择盘点单。
- 提交时 `Idempotency-Key` 采用一个草稿一个 UUID，网络失败原 UUID 保留；状态查询 `GET /api/v1/submissions/{UUID}?countNumber=...`。
- 标签 `STA_0` 不过滤，完整二维码匹配 `XLABELDTL.QRCOD_0`；箱码由数据库返回 `XLABELDTL.PID_0`。

## 海康 PDA 扫码现场诊断

1. 打开 APK「连接与设备设置」→「硬件扫码诊断」，查看当前广播 Action/Extra；默认是 `com.service.scanner.data` / `ScanCode`。
2. 使用 PDA 的物理扫码键对任意**测试条码**扫描；面板会显示是否收到事件、时间、格式类型和字符长度。**不会打印完整二维码**。
3. 如果未收到，按海康设备扫描服务设置或原厂文档填写正确的广播 Action、条码字符串 Extra 名称；点击「应用扫码参数」，接收器自动重新注册，再扫描验证。
4. 进入真实盘点界面，先扫测试库位、再扫箱码。后台 API 必须已连接、两套帐套写入开关须分别核验后开启。**扫描广播可被其他 Android 应用模拟，不能作为服务端授权的凭据**；旧版服务端密钥或明确启用的内网免密策略及业务 SQL 校验仍必需；当前局域网使用 HTTP 明文传输，仅可在可信隔离网络使用。
5. 如果因设备扫码服务使用键盘模拟而不是广播回传，请在设备扫描服务中切换为广播输出；不能以 Debug 的手输模拟成功作为海康真机扫码验收。

## APK 构建与工件

- GitHub Actions [StockCount MAUI PDA Android Build](../../.github/workflows/pda-android-build.yml) 现支持手动 `Run workflow`；先运行 Core 单元测试，再构建 APK、验证实际 APK 文件/打印 SHA256，成功后上传 `StockCount-PDA-Android-Debug-APK` 工件（保留 14 天）。
- 这只是 **Debug 签名的测试版安装包**，不代表 XTEST/COB 真库写入已验收。当前受控内网联调采用 HTTP，不需要 Android 信任 PFX；但设备 Key 和业务数据会在网络中明文传输，切勿暴露至公网。
- 安装验证示例：`adb install -r <实际生成的apk路径>`，再用 `adb logcat` 排查崩溃和广播事件，但不要将真实二维码或企业密钥原文上传公开 Issues。

## 待验收和待增强

- 海康型号、Android 版本、广播 Action/Extra、PDA 实体扫码键的真机联调。
- Android 系统杀进程后的待确认提交 UUID 和草稿已通过 `SecurePendingSubmissionStore` 编码为加密持久化，**仍需真机杀进程/复测确认**。普通“尚未点击提交”的草稿未持久化，离开页面时会提示。
- 保存过程的设备审计标识和本地日志策略。
- API XTEST/COB 实际写入/回滚/并发验收尚未完成，两帐套均由服务端独立授权（首次默认关闭）。

详细步骤：[写入工作流](../../docs/WRITE_FLOW_IMPLEMENTATION.md) · [API 契约](../../docs/API_CONTRACT.md) · [安全与环境](../../docs/SECURITY_AND_ENVIRONMENTS.md)。

## 库位扫码错误提示

先扫库位再扫箱码。识别出箱标签但尚无库位时提示先扫描库位；现场确认库位二维码为 `LC.` + 库位值（例如 `LC.DEMO-01`）。APK 和 API 使用共同解析器，先提取值再检查 1–10 字符及控制字符，兼容纯库位码。拒绝空 LC、重复前缀、复合字段及其他已知业务码。界面和最终 XCOUTD.LOC_0 只使用服务端确认的库位值，不含 LC 前缀。符合约束时，API 在当前帐套 STOLOC 中按 LOC_0 检查存在性；站点和仓库一致性由后台分帐套独立配置，默认均关闭。两项均启用时保留精确范围重复记录拒绝；不存在、启用的维度不匹配、精确范围重复记录、数据库查询失败分别反馈。现有 APK 兼容错误码 LOCATION_OUTSIDE_WAREHOUSE，显示通用站点或仓库不匹配提示。无效扫描不会改变当前有效库位；如操作员已明确确认丢弃未提交草稿，则仍遵守原草稿保护流程。新 APK 配合新版 API 才有完整分类，旧 API 的 LOCATION_INVALID 不会被误解成库位不存在。


### 箱码识别（现场修正）
显式 `LC.` 标签只走库位校验；无前缀且满足库位格式的短码先查 STOLOC，明确不存在时可转箱码查询；其他符合 QR 长度与字符约束的扫描值直接查询 `XLABELDTL.QRCOD_0`，不要求 `ID.` 开头或包含 `@@`。未确认库位时禁止查询箱标签；箱码只以数据库匹配结果为准，不以显示箱号或二维码数量代替完整原文。保留原始码，仅去除扫码结束 CR/LF。

现场箱码由 API 统一解析：先精确查询 QRCOD_0，零匹配时提取结构化 ID. 字段查询 PID_0；多条匹配拒绝，查询异常不降级。扫码和提交事务使用同一后端规则，保留扫码原文及请求 UUID，不修改标签数据。需更新后台 API。

2026-11-25 真机反馈：取消成功全屏蒙层与一秒等待；本地已确认草稿清理后立即开放下一箱扫描，Toast 仅视觉反馈，不拦截输入。仍保留未确认请求保护及错误弹窗。

已盘记录（2026-11-25）：数量显示使用 decimal 可选小数位格式，仅去掉末尾无意义的零，保留全部有效精度；数量与单位合并显示，时间移至库位同行右侧，长数量可换行。仅调整客户端显示，不改 API、SQL 或保存精度。

2026-11-25 扫码盘点 V2：依据确认的 HTML 预览改成平面高密度作业面板、对齐字段、站点/仓库摘要、权限标签和固定底部数量输入/主按钮；移除常驻人工数量说明。保留原业务工作流与 API，不把模拟扫码控件带入 APK。Android 原生布局与IME仍需实机验收。

2026-11-25 性能专项：设置页新增可复制、可清空的内存性能报告；扫码界面增量刷新、会话配置缓存、安全草稿线程减负。真实诊断口径及 Debug/Release 验收流程见 [PDA 性能计划](../../docs/pda/PDA_PERFORMANCE_PLAN.md)。不改变业务规则及 V2 作业页布局。
