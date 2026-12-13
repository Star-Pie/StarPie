# 测试、证据与验收规范

## 1. 验证层级

| 层 | 目的 | 默认执行者 |
| --- | --- | --- |
| 静态检查 | 范围、格式、已知调用禁区 | AI |
| 单元/确定性护栏 | 数据转换、不变量、纯逻辑 | AI |
| Release 构建 | 编译、引用、生成器 | AI |
| `--plugin-selftest` | 插件宿主端到端且无真实副作用 | AI |
| UIA/pywinauto | 设置 UI、语言、插件页 | 用户明确运行 |
| 实机 | 手感、DPI、钩子、系统动作、硬件 | 用户 |

验证必须绑定当前 diff 或候选提交。旧日志、执行者自报成功和“窗口看起来正常”都不是当前候选证据。

## 2. 普通命令

```powershell
dotnet build .\WinPieGestures\WinPieGestures.csproj -c Release --nologo
dotnet run --project .\WinPieGestures\WinPieGestures.csproj -c Release -- --plugin-selftest --skip-invoke
git diff --check
git status --short
```

按任务运行 `scratch/` 中的专用验证器。不要为了得到绿色结果删除断言、扩大 `NoWarn` 或忽略退出码。

## 3. Bug 验证

修复前先建立失败证据：

1. 写清输入、环境、预期和实际结果。
2. 找到最小触发路径，区分 UI 显示、数据持久化、执行调度和平台差异。
3. 优先写会在基准版本失败、修复后通过的确定性测试。
4. 如果只能人工复现，记录可重复步骤和观察点；不要伪造自动覆盖。
5. 修复后运行邻近回归，不只重跑新测试。

## 4. PluginSelfTest 纪律

`PluginSelfTest.cs` 的 `[0]`…`[7]` 及子段号是结构契约。修改前后比较集合：

```powershell
rg -o '\[[0-9][a-z]*\]' .\WinPieGestures\Plugin\PluginSelfTest.cs |
  Sort-Object -Unique
```

- 不整文件重写，不在冲突处理中整体取一侧。
- 新断言先证明能够失败，再接受其通过结果。
- 探针必须无副作用：空命令、空动词、空布局、无效坐标或空映射。
- 自检要测试运行时交出来的数据，不只重复测试声明本体。
- 构造器若会自动补默认值，空输入探针要绕开该补齐，保证真的测试缺失字段。

现有关键覆盖包括：能力与服务交叉门禁、安装确认 i18n、插件卡片与动作面板文案、插件设置页数据流、空参数双层校验、卸载租约和 ALC 回收。修改这些区域时先定位对应段落。

## 5. UI 回归套件

`tests/` 会弹 GUI，默认由用户运行：

```powershell
python -m pytest .\tests -v
```

| 文件 | 范围 |
| --- | --- |
| `tests/test_settings.py` | 设置窗口、滑块、页签、方案与快捷键录制 |
| `tests/test_plugins.py` | 插件页渲染和扫描目录语义 |
| `tests/test_i18n.py` | 切换语言后的 CJK 残留台账 |
| `tests/conftest.py` | 隔离 AppData、启动和候选程序定位 |

夹具纪律：

- 要改变启动前状态时自己调用共享 `launch_app()`；已经启动的 `app` fixture 无法倒序修改现场。
- 不复制候选 EXE 搜索逻辑，复用 `find_exe()` / `launch_app()`。
- 不手工写只有一个字段的假配置。先让程序生成默认配置，再修改目标字段。
- 插件和 i18n 测试需要固定网络现场，避免 catalog 返回时机改变观测集合。

## 6. i18n 台账

`tests/i18n_baseline.json` 是棘轮而非“零中文”断言：当前观测集合必须是基线的子集，只允许减少，新增即失败。

修完一批后由人工明确更新：

```powershell
$env:STARPIE_I18N_UPDATE_BASELINE='1'
python -m pytest .\tests\test_i18n.py -v
Remove-Item Env:\STARPIE_I18N_UPDATE_BASELINE
git diff -- .\tests\i18n_baseline.json
```

更新基线是标定，不是验收；命令以 skipped 结束不能算通过。必须审查基线 diff。

已知边界：

- 只覆盖实际渲染并进入 UIA 树的控件；折叠页和空列表模板可能不可见。
- `DataTemplate` 的命名域使静态 Name 扫描失效；应绑定本地化属性或提供 AutomationId。
- 插件列表为空时，插件卡片模板不会实例化，应由 `PluginSelfTest` 的专用段落补位。
- 版本/更新时间等动态文本和 OS 自带窗口按钮需要归一化或排除。
- About/更新日志正文不纳入普通设置 i18n 台账。

## 7. 证据格式

每次交付至少记录：

- 仓库和 worktree 的绝对路径。
- 基准提交或比较 ref。
- 实际 changed paths。
- 每个命令、退出码、运行时间和关键输出。
- 自动未覆盖的部分及原因。
- 人工验收清单与状态。

中高风险任务由独立执行者/模型复核 diff 与证据。复核者不能只读取实施者总结；要读取实际变更并重新运行关键门禁。

## 8. 完成判据

只有同时满足才可说“完成”：

1. 范围内实现存在且 diff 可解释。
2. 规定自动门禁在当前候选上通过。
3. 未引入新的警告、范围违规或未说明副作用。
4. 必需的独立复核通过。
5. 任务要求的人工门禁通过。

否则使用“实现完成、待人工验收”“自动门禁通过、独立复核未完成”或“未完成收口”等精确状态。

## 音效完整插件化候选（beta.7）

- `scratch/test_sound_forensics.csproj` 的292项断言针对生产音效插件和真实控制器语义接缝；宿主不得重引入播放/音效配置。
- `plugin/StarPie-Official-Plugins/tests/starpie.plugin.sound/Sound.Tests.csproj` 为SDK/BCL控制台行为测试，Mock后端，不执行真实试听动作、GUI或系统操作。
- `scratch/beta7-sound-probe` 保留旧红态断言，迁移后必须全绿；不把配置中合法静音误当资源失败，不修改真实播放时刻。
- Root配置的旧音效键经JsonExtensionData往返，插件只读迁入私有sound.json；覆盖显式false、未知方案字段、重复迁移、失败/取消不覆盖源数据。
- 根CI需检出官方子模块；先独立提交插件，再更新主仓库指针。源代码测试通过不等于官方包/catalog已经发布。

当前双仓库候选指纹、准确命令/退出码、独立复核与实机验收清单见[音效迁移验收记录](plans/beta7-sound-plugin-verification.md)。日志及编译产物保留在被忽略的 `scratch/beta7-verification/`，不作为产品或源码提交。

## 原生动作与插件分流回归

使用本轮时间戳候选的绝对路径作为 `$candidate`，下列探针不执行真实系统动作：

```powershell
dotnet run --project scratch/native-action-tests/NativeActions.csproj -c Release "-p:StarPieCandidateDir=$candidate"
dotnet run --project scratch/t6-launch-tests/LaunchPlacementTests.csproj -c Release "-p:StarPieCandidateDir=$candidate"
dotnet run --project scratch/catalog-tests/test_catalog.csproj -c Release "-p:StarPieCandidateDir=$candidate"
dotnet run --project scratch/input-panel-tests/InputPanelTests.csproj -c Release "-p:StarPieCandidateDir=$candidate" -- "$candidate"
$dll = Join-Path $candidate 'StarPie.dll'
$hash = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
$fixture = Join-Path $PWD ('scratch/macro-input-tests/bin/fixture-' + [guid]::NewGuid().ToString('N'))
dotnet run --project scratch/macro-input-tests/MacroInputTests.csproj -c Release "-p:StarPieCandidateDir=$candidate" -- "$dll" $hash "$fixture"
```

- 回归覆盖十三种原生动作的轮盘和面板队列分流、十一项回迁动作的可见性、模拟输入与 SDK 服务直连、旧引用与别名、隐藏槽位、明确禁用、启动权限、显示器快照、SDK 废弃签名和登记表往返。配合 `--plugin-selftest <独立测试插件 DLL> --skip-invoke` 检查普通插件。
- `catalog-tests` 模拟名单外的 `starpie.builtin.*`，验证目录与缓存过滤、安装和清单拦截、启动扫描排除，保留新版 OCR 与相近但不同的前缀。`native-action-tests` 验证名单外的绑定、登记及文件不被迁移或删除。
- `native-action-tests` 还会在独立的 `fixtures` 下创建十二个不可加载的模拟旧包。覆盖在线和离线来源、旧版与新版清单、外部路径和重复登记、哈希不符、私有文件与新版 OCR 保留、文件占用、存档损坏或写入失败、注销中断重试、再次导入和重复启动。不得将探针指向真实插件目录。
- OCR：在独立插件仓库运行 `dotnet run --project tests/starpie.plugin.ocr/Ocr.Tests.csproj -c Release`，并对该候选 DLL 运行主程序 `--plugin-selftest <OCR DLL> --skip-invoke`。检查命令页、代际和普通插件入口，不执行真实识别。主仓库原生动作探针另验证旧配置、禁用、插件缺失、SDK 转发与保留的截图门禁。
- `scratch/test_onboarding.ps1` 和 `scratch/onboarding-download-tests/run.ps1` 是旧安装引导的历史探针，只接受 `-LegacyStarPieCandidateDir` 指定的回迁前版本，不作为当前候选通过证据。
- 人工检查：无插件、关闭插件系统、旧版升级三种环境。确认设置不再提示安装，轮盘、子动作、手势、动作面板的编辑与执行正常，禁用项不会恢复，宏等普通插件仍能独立启停。真实启动、OCR、窗口操作与视觉效果由用户验收。

## 进程运行时审查回归

`scratch/process-runtime-review-tests/test_process_runtime.csproj` 必须传入明确的 `CandidateDirectory`，引用该目录中的宿主与 SDK；启动时验证宿主副本哈希，避免嵌套旧产物污染引用。
探针覆盖普通用户令牌策略、参数往返、资源所有权、有限输出、清单与文件包完整性、导入及在线确认。载荷为无执行能力文件，HTTP 使用内存 handler，不启动真实目标。
`legacy-launch` 与 `legacy-catalog` 包装工程链接已有探针到同一候选，不修改旧探针源码、不使用默认主程序输出。

最终命令、红绿证据和原生权限／管道／GUI人工门禁见 [进程运行时审查修复](plans/process-runtime-review-fixes.md)。

## beta.3 四项宿主改进

定格、保存反馈、自启动适配层及SVG批量导入的候选绑定、反例、自动证据边界与实机清单见 [四项改进验收](plans/beta3-four-features-verification.md)。`beta3-pinned-tests` 与 `beta3-svg-tests` 必须传入实际时间目录；自动测试不注册真实任务、不安装输入钩子、不执行真实动作。

## beta.4 更新重启与退出交接

`scratch/update-restart-tests`、`scratch/update-payload-tests` 必须显式绑定实际 `StarPieCandidateDir`；脚本夹具 `scratch/update-script-tests` 必须传入 `--candidate` 和独占 `--output`。它仅执行已记录适配的文件夹具，禁止启动真实应用、覆盖安装目录或执行插件动作。原版失败、新候选通过的最终确认反例、跳过项、既有 i18n 静态误报及人工门禁见 [更新重启与退出交接](plans/restart-update-reliability.md)。

## beta.4 临时小键盘

输入会话、插件模型／存储、非显示WPF布局、当前候选哈希与实机门禁见[临时小键盘验收记录](plans/temporary-keyboard-verification.md)。输入后端必须在实际发送前命中替身；1824的真实路径越界记录保留，不能将该轮记为安全通过。1827经独立静态路由核对后，主代理23组接缝测试通过；真实输入仍由用户验收。
