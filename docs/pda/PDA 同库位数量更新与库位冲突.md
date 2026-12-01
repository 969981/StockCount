---
title: "PDA 同库位数量更新与库位冲突"
aliases: ["PDA-UPDATE-01～11", "PDA 复盘数量更新"]
created: 2026-11-27
updated: 2026-12-01
status: implemented-unverified
area: pda
tags: [StockCount, PDA, SQL, transaction]
---

# PDA 同库位数量更新与库位冲突

## 已确认业务规则（PDA-UPDATE-01）

用户确认“托盘码”指当前扫描的 XCOUTD.LOC_0，不是 PALNUM_0。按当前帐套全表查 BOXNUM_0；无记录新增，同单同库位唯一记录允许更新数量，跨库位/跨单/多条历史记录拒绝，不允许移动箱、自动去重或新增跨单重复。XTEST 与 COB 独立。原数量只显示，必须人工输入新数量，允许0；两数量列同值，物料/批次/单位/系数不兼容时禁止更新。原有单据状态规则保持。

## API/SQL（PDA-UPDATE-02～05）

- 旧 POST /labels/resolve 不传 locationCode 时保留全帐套重复布尔值。传 locationCode 则新增 decision，mode 为 New、Update、LocationConflict、CountConflict、Ambiguous、Unsupported 或 UpdateDisabled；存在唯一记录时附 ROWID 字符串、原单号/库位/数量/单位/修改时间、SHA256 版本快照。
- 新增仍走 POST /inventory-counts/{countNumber}/items；旧客户端不会自动更新。PATCH /inventory-counts/{countNumber}/items/{detailId} 请求含 rawQrCode、boxNumber、countedLocation、countedQtyStu、expectedVersion 和 Idempotency-Key。
- 更新事务 Serializable；获取同原新增路径的帐套+canonical PID 应用锁；重新核验单头、库位、标签、全表唯一记录、ROWID、精确单号/库位/箱码、物料/批次/单位/系数、原版本。只有一行命中才更新 QTYSTU_0、QTYPCU_0、UPDDATTIM_0、UPDUSR_0；UPDTICK_0 由已核实的 Sage X3 原生触发器维护，禁止应用主动递增。读取更新后行复验数量、版本及保留字段。不改 ROWID、AUUID、PALNUM、LOC、创建信息，不改标签/库存/表头。
- 不新增 ERP 辅助表，不保存独立更新历史回执。新增使用原 XCOUTD.AUUID_0，数量更新不覆盖 AUUID。
- GET /submissions/{requestId}?countNumber=... 仅查询原生新增 UUID 和当前明细数量；更新 UUID 无独立持久回执。断网后保留原快照、数量、UUID，重试原版本；若版本变化，拒绝再次写入并提示重新扫码核对当前数量，不推断是谁修改。
- TestQuantityUpdatesReviewed / ProductionQuantityUpdatesReviewed 默认 true，显式 false 仍可禁用；原写入开关、结构审核、审计用户及 SQL 权限仍有效。不需要部署辅助表。尚未执行真实 SQL。

## PDA（PDA-UPDATE-06～09）

新增蓝色提交、更新橙色“更新盘点”及原数量，新数量留空，仍使用现有键盘自动滚动和紧凑操作栏；冲突红色持久卡片显示原单号、库位、箱码、数量、修改时间，禁用数量/提交，不弹出键盘。普通红色提示沿用2秒及失败音1000ms震动。更新成功“更新成功！”及成功音200ms，收键盘、清箱保留库位。未知结果保留确认流程。已盘记录仍只读/默认关闭、原 ROWID 不变所以总行数不变；历史仅显示当前数量与原生修改时间，不推断旧数量或更新者。

## 部署与验收（PDA-UPDATE-10～11）

1. 仅在隔离 XTEST，用 DBA 核验物理字段、索引、触发器、X3 原生 XCOUTD_UPDTICK 是否启用及仍按盘点单范围递增/回绕、审计字段与业务副作用、单位约束、权限及备份。
2. 不执行任何辅助表迁移；仅审核原生 XCOUTD 所需字段的 UPDATE 权限。
3. 新 API/PDA 同时部署；数量更新默认开启，显式 false 仍有效。COB 独立核验写入权限及字段。
4. XTEST 验证新增100、同库位改120、原 ROWID/AUUID/LOC/PALNUM 不变、两数量列120、总行数不变；跨库位/单号/多条、单位异常均拒绝。两设备持同一旧版本仅一台成功。断网重试旧版本不得重复写入；版本冲突重新扫码核对。新增 UUID 查询返回当前数量而非历史数量。验证触发器、事务回滚及 DBA 审计。
5. 真机验证更新按钮、空输入、冲突卡片、音量/震动/2秒、键盘、长库位及窄屏、已盘分页刷新。CI 单测/编译不是 XTEST 实库或真机验收。未完成 COB 审核不开放写入。

关联：[[docs/API_CONTRACT]]、[[docs/database/BUSINESS_SQL_REFERENCE]]、[[docs/pda/00-PDA扫码知识地图]]。

## 2026-12-01 现场故障与修复

COB、XTEST 均确认启用 AFTER UPDATE XCOUTD_UPDTICK，按 CUNNUM_0 对同单全部明细计数递增，999999999→1。旧版应用重复递增导致 UPDATE_POSTCHECK_FAILED；现场只读确认失败后原数量未变。本修复删除 SET UPDTICK_0，后置核验严格检查原生计数及不可变字段；日志记录失败字段名和计数预期/实测，不上传现场数据。原版本仍包含原生计数，其他箱更新可能导致保守冲突，须重新扫码；后续独立研究行级业务版本及 ABA/时间精度风险，当前不放宽并发保护。接口不变，已扫码旧快照仍按原版本保护。需在 XTEST 实库验证多行触发器、计数回绕、同箱竞争及不同箱冲突后再部署 COB。详见 [[docs/database/schema/XCOUTD]]。
