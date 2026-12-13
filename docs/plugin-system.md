# 插件系统工程规范

涉及 `plugin/sdk/`、`WinPieGestures/Plugin/`、插件动作 UI、安装、启停、能力或官方插件时，必须先读本文件。更完整的执行链与 API 参考位于 [`../plugin/docs/`](../plugin/docs/)。

## 1. 三层边界

| 层 | 路径 | 规则 |
| --- | --- | --- |
| SDK 契约 | `plugin/sdk/StarPie.Plugin.Abstractions/` | 插件唯一可引用的 StarPie 程序集；公共 API 只增不改 |
| 宿主实现 | `WinPieGestures/Plugin/` | `PluginHost` 是主程序唯一接缝，运行时和路径模块在此实现 |
| 样例 | `plugin/samples/` | 展示契约用法，不成为宿主依赖 |

插件工程必须满足：

1. `TargetFramework` 不高于宿主（`net8.0-windows` 或 `net8.0-windows10.0.19041.0`）。
2. SDK `ProjectReference` 带 `<Private>false</Private>`，避免两份 SDK 导致类型身份分裂。
3. 只引用 SDK 和 BCL，禁止引用主程序 `StarPie.dll`。
4. 默认零 NuGet 依赖；新增依赖需单独论证体积、加载与卸载影响。

## 2. 注册、词条和动作

- `Initialize` 中的动作、图标、词条和设置页注册先暂存；成功返回后由 `PluginCatalog.Commit` 原子提交，失败则全部 `Discard`。
- 词条提交发生在动作初次注册解析之后，因此 `Commit` 完成词条后必须调用 `ResolveStagedDisplayNames` 再解析一次。不要要求插件依赖“先注册词条、再注册动作”的隐式顺序。
- 普通插件动作的数据模型固定为 `Type="Plugin"` 与 `PluginActionRef`；UI 顶层只有一个“插件动作”，子下拉按插件名分组。
- 分组重名统计按插件去重，不能按动作条目计数。
- `SelectedPluginActionFullId` 忽略绑定刷新产生的空写入；切换类型或普通属性通知不得清空原引用。
- 插件图标键使用 `plugin:<pluginId>:<shortKey>`。SVG 只使用项目解析器可靠支持的基础路径指令。

## 3. 参数表单与设置页

- 插件声明 `ParameterField`，不提供 XAML。宿主统一用 `PluginParameterForm` 渲染主题、布局和验证。
- 支持字段以 SDK 当前定义为准，包括文本、多行、数字、布尔、目录、文件、枚举、快捷键、颜色和 KeyMap。
- 保存前与执行前都走 `PluginHost.ValidateActionParameters`：先宿主声明校验，再插件 `Validate`。
- `Bool` 未填视为 false；取消勾选必须写入 false。
- 数字始终以 `InvariantCulture` 读写。
- 可选数值不得用 0 表示“未填”，必须区分缺失与显式非法值。
- 原生动作使用 `NativeActionFields` 和现有表单，不需要插件实例；快捷键录制和文本编辑保留专用控件。插件编辑器仅为普通 `Plugin` 动作查找贡献点。

插件级设置页使用 `ISettingsPageRegistry`：

- 优先级为动作参数 > 插件设置 > 内置默认。
- 设置页声明在 `Initialize` 代码中，不复制到 `plugin.json`。
- 不为设置页新增回调、事件订阅或虚假能力位；插件在使用时读取当前值。
- `PluginParameterForm` 与 `IPluginParameterTarget` 同时服务动作参数和插件设置，不写第二套表单。
- `ActionItemParameterTarget` 报告未声明键；`PluginSettingsParameterTarget` 允许插件私有键。
- 标题和标签在用户点击设置时解析，此时词条已提交。`HasPage` 至少要求一个字段。
- 关闭窗口时落盘，避免逐按键重写 JSON。校验问题显示但不偷偷丢弃输入。

## 4. 运行时、租约与卸载

- SDK 1.14 的 process 形态由宿主合成动作贡献点，沿用同一激活、租约和动作队列；不创建插件 ALC。受控普通用户启动返回拥有型进程及输出资源，动作返回不释放管道。细节见 [进程运行时](../plugin/docs/plugin-process-runtime.md)。

- `PluginRuntime` 管理实例、激活、状态、租约、停止和 ALC 卸载。
- `PluginActivationCoordinator` 只查找、检查状态、合并并发加载和调用 `PluginInstance.Load`；不得更改用户的 `Entry.Enabled` 偏好。
- `action-execution`、`interaction-event`、`wheel-structure` 等路径使用强类型模块。不要退化成中央字符串路由。
- 动作可对已启用但未加载插件做惰性加载；广播事件不得因此加载插件；结构 Provider 只按明确引用加载并有缓存回退。
- 每次自定义 `Validate`、`ExecuteAsync`、事件回调或结构查询都持有 `PluginInvocationLease`。超时或向用户返回后，租约仍保持到真实 Task 结束。
- `DisableAsync` 顺序为：写入禁用偏好与关闭新入口 → 撤销路由 → 发送取消 → 等活动租约归零 → `Shutdown` → ALC 卸载。
- 普通停用默认等待 5 秒；超时返回 `Pending` 并继续后台观察，不强制卸载。更新、覆盖或卸载只有完全停止后才能继续。
- 设置页不得在 UI 线程同步执行插件动作。“测试”按钮调用 `ExecuteForTesting`，进入真实动作队列，并传入 `Clone()` 快照。
- 会画窗口的插件只在确有工作时 `Dispatcher.Post`；空投递也会留下握住插件闭包的 `DispatcherOperation`，导致 ALC 探针失败。

## 5. 能力门禁

SDK 1.12 候选通过可选派生上下文 IImageCapturePluginContext / ITextResultPluginContext 提供有界 BGRA32 截图及主题文本结果窗口。旧 IPluginContext 属性保留；`CaptureAndRecognize()` 保留签名并标记废弃。新文本结果服务分别在展示、复制、打开时检查 Ui / Clipboard / Process；打开仅接受显式 HTTP(S)，不会记录私密链接。完整契约和限制见 [图片工具 API](../plugin/docs/image-tools.md)。

SDK 1.13在上述接口上增加动态语言标题、可选增强服务广告及静态插件名称/说明翻译。扫码插件最低 apiVersion=1.12，检测到增强服务时使用动态标题，否则回退到已翻译的 ShowAsync 标题。SDK 1.11 缺少原始图片服务，仍拒绝扫码插件；新宿主继续接受旧 SDK 插件。主程序版本号与 SDK 程序集身份保持不变，兼容判断使用实际最低 API 次版本。

宿主服务通过 `PluginHostServices` 和 `PluginImageTools` 里的适配器直接复用输入、启动、窗口、剪贴板等底层模块。不要重新构造动作、递归入队或从插件获得原生分派器。旧 SDK 的能力约定不变。

产生后果的宿主服务检查各自能力：

| 服务 | 能力 |
| --- | --- |
| 命令、Shell 动词 | `Process` |
| 窗口移动、置顶、透明度、切换 | `WindowControl` |
| 截屏与识别 | `ScreenCapture` |
| 系统控制与输入模拟 | `InputSimulation` |
| 呼出宿主轮盘并接管点击 | `Wheel` |
| 键盘空间映射 | `InputRemapping` |

- 门禁在 `Guard` 之外抛 `PluginCapabilityDeniedException`，不能被吞成普通 false。
- 元数据（终端、动词、布局、范围）不受门禁，插件声明参数时可以读取。
- 能力标签必须对应真实强制点，不能复用语义相近但后果不同的能力。
- 进程内插件仍可直接调用 BCL/PInvoke；门禁是授权说明与宿主服务后果的一致性机制，不是安全沙箱。
- process 插件不持有宿主服务，能力声明仅为告知；普通用户启动仅约束新建目标进程，不覆盖目标自行提权或已有实例转发。在线、引导、离线及社区导入均须在落盘前完成对应运行形态确认。
- 既有公共服务不能事后补破坏性门禁；新增能力与强制点同一版本落地。
- 能力确认文案集中在 `PluginCapabilityLabels`，存词条键而不是缓存后的翻译。

## 6. 官方插件、安装与目录

- 社区进程插件通过目录中的 plugin.json 导入；官方 process 包核对完整 files 清单和 runtime 一致性，复制时保留自身私有依赖。assembly 继续使用旧完整性契约及宿主 SDK 去重规则。

- 十一项基础动作由主程序直接实现，截屏识字是独立插件。`StarPie-Official-Plugins` 只构建扩展插件，宿主不编译、复制或随包携带其 DLL。
- `程序目录\plugin\` 是社区候选扫描区：宿主只读、不创建、不删除；社区插件不能使用 `starpie.*` 保留 ID。
- `%LOCALAPPDATA%\StarPie\plugin-data\` 是可写宿主区：安装包、官方/社区插件、登记表、健康状态与插件数据都在这里。
- 官方和社区插件都只能通过 `Type="Plugin"` 与有效的 `PluginActionRef` 派发。官方身份用于来源、安装和保留 ID 判断，不提供顶层动作接管权限。
- `PluginManifest.ClaimedTypes`、`PluginApi.TypeClaimsMetadataKey`、`PluginTypeClaim` 仅保留已废弃的二进制契约。宿主不解析程序集认领键，不读写清单或登记表中的认领数据。
- 官方 `module-catalog.json` 只接受 `schemaVersion=2`：模块记录 `id + versions`，包字段、宿主上下界、SDK 与目标框架要求属于每个历史版本。客户端、缓存和手动安装共用最高兼容版本选择；不保留旧客户端默认包，不自动降级。发布工具可迁移 v1 历史，客户端不接受 v1。
- 用户确认后的官方在线首次安装默认启用插件并登记开机预加载。更新保留已有的启用与预加载偏好。实际开机预加载仍受全局开关、安全模式和插件启用状态控制。
- 插件页可保存官方原始 `.spkg` 离线包，可通过文件导入入口安装。离线导入只接受内置或此前获取的可信目录中的完整包大小/SHA-256，包内或旁置目录不能自授官方身份；随后复用 manifest、PE、兼容性与权限确认。新项默认禁用，更新保留用户偏好，不自动联网。内置目录仅含元数据，来源与更新纪律见[离线导入验收记录](plans/plugin-offline-import-verification.md)。

基础插件引导已取消。插件市场（在线、缓存、离线种子）在完整校验后过滤整个 `starpie.builtin.` 命名空间。安装、清单验证和运行时扫描也拒绝此前缀，包括名单外的 ID 和官方包。前缀包含末尾的点，不影响 `starpie.plugin.ocr` 或 `starpie.builtin-tools.*`。**拒绝使用不等于允许删除**：只有 `LegacyActionMigration` 明确列出的十二个旧模块才参与配置迁移和文件清理。

### 升级时清理旧官方动作包

- 正常启动完成配置迁移后，由 `PluginHost` 在后台检查当前可写宿主区的登记。即使关闭插件系统也可清理，不加载插件、不联网。安全模式、配置回退、多开、测试和无界面诊断不安排清理；打开设置和导入方案不触发清理。
- 只处理 `LegacyActionMigration` 列出的十二个旧 ID，要求官方在线或离线安装、登记与目录名一致、没有外部路径或重复占用，且包清单、版本、入口类型与程序集 SHA-256 一致。没有登记、来源不明、目录链接或文件不匹配时保留原状。不会按前缀删除，也不会触碰 `starpie.plugin.ocr` 或只读扫描区。
- 先原子保存禁用偏好和校验摘要到 `plugin-data/retired-builtins.v1.json`，再用校验时的文件句柄删除旧 DLL、`plugin.json` 和 `module.manifest.json`。只移除空的 `data` 和空的包目录，保留用户文件与设置。成功后移除对应健康记录和登记；占用或中断时下次正常启动重试，已替换的文件不续删。

## 7. 调度、失败与元数据

- 可能耗时上百毫秒的动作声明 `Background`，避免占用唯一顺序动作线程。
- 环境不满足（例如硬件不支持）不是插件故障；返回可见但非失败结果，避免连续失败 5 次触发隔离。
- 宿主服务的元数据只有一份来源，并在访问时读取当前语言，不缓存翻译。
- ShellTool 配置存短 ID；执行体兼容短 ID 与规范 Verb。`Verbs` 仅用于展示，不作为旧配置白名单。
- SDK 版本字符串与 major/minor 常量需要自检保持一致；每次新增公共服务同步更新版本演进注释和契约测试。
- 当前 SDK API 为 1.13；主程序版本升至 2.0.0 不改变 SDK major 或程序集身份。1.8 增加 `ProcessLaunchMode`、三个显式模式启动入口与通用旧值回填；1.9 增加派生自 `IHostWheelService` 的 `IHostWheelSessionService`。1.10 增加可选交互上下文和只读贡献，旧同步事件契约不变；1.11 增加滑块、配置分区、同插件设置命令及可隐藏的兼容动作。1.12 增加有界图像获取与文本结果服务，1.13 增加动态本地化标题和增强服务检测；最低 1.12 消费者须检测增强接口并回退，不能直接依赖高版本方法。宿主/SDK/框架兼容分别校验，显式最高宿主限制仍生效。
- 三态启动权限由原生编辑器声明，保留在 `ExtensionData.launchMode`；未声明新值时可回填旧 `RunAsStandardUser`，显式新值优先，回填不自动写盘。固定权限启动失败或用户取消授权时，不得改用其他权限重试。
- 轮盘会话服务装配到对应插件实例，通知与实例 generation、活动调用租约绑定。旧实例的服务不得操作重载后的会话；插件只追踪自己呼出的轮盘，不复制宿主扇区执行逻辑。

## 8. 必跑验证

1. `dotnet build WinPieGestures/WinPieGestures.csproj -c Release --nologo`
2. `--plugin-selftest --skip-invoke`
3. 修改 `PluginSelfTest.cs` 前后比较段落标记集合，任何缺失都要说明替代护栏。
4. 按范围运行 `scratch/check_test_button_thread.py`、`scratch/check_i18n.py` 等静态护栏。
5. `git diff --check` 和范围审查。
6. SDK、能力、停用、配置迁移或安装流程改动需要独立审查与用户实机验收。

新增自检断言必须证明会红：使用安全变异、基线失败或可复现反例。仅检查源文件是否包含某个字符串不能证明功能正确。

## 9. 统一交互路径文档入口

SDK 1.10 当前源码候选的文档已分为四层：

- [API 第 5 节](../plugin/docs/plugin-system-api-and-performance.md#5-交互事件-api)：签名、字段/枚举、激活前提、注册异常、线程/背压与取消。
- [快速入门第 9 节](../plugin/docs/plugin-development-quickstart.md#9-实现第一个交互贡献)：SDK/BCL 观察插件、清单、启用/预加载与无副作用验证。
- [架构第 13 节](../plugin/docs/plugin-system-architecture.md#13-交互事件路径的完整调用过程)：模块归属、实际生产时点、锁内冻结/锁外发布及兼容边界。
- [架构图第 10 节](../plugin/docs/plugin-system-architecture-map.md#10-交互事件调用主路径)：注册/回滚、Render、队列、撤回竞态和停止排空五条图。

发布边界与人工门禁不能被文档或无 GUI 绿色结果替代；beta.7 音效插件迁移已形成源码候选，双仓库证据、独立复核与剩余门禁见[迁移验收记录](plans/beta7-sound-plugin-verification.md)。

## 输入面板（SDK1.15候选）

新增SDK1.15的独立[输入面板服务](../plugin/docs/plugin-input-panels.md)用于临时小键盘等非激活窗口，复用宿主目标会话和动作队列；不安装该插件时不创建键盘窗口。旧同步输入和上下文接口保持兼容。候选及人工门禁见[小键盘验收](plans/temporary-keyboard-verification.md)。

## 音效插件归属（beta.7）

`starpie.plugin.sound` 是官方独立源码候选，订阅SDK1.10的交互事件，不借用旧同步轮盘接口。宿主不提供音效引擎、专用配置或专用编辑器，只保留通用事件/插件设置与未知配置数据。插件声明FileSystem用于旧配置读取、采样和明确的方案文件IO，初始化不发声，不自动改变启用/预加载偏好。插件未安装、禁用或加载失败时无音效兜底。

## 截屏识字插件

`starpie.plugin.ocr.recognize` 是正常后台插件动作，配置页命令 `configure` 不出现在新建动作列表。主程序不持有 OCR 引擎、识别接口配置或结果窗口。旧 SDK `ScreenCapture.CaptureAndRecognize()` 检查 `ScreenCapture` 后只入队，正常经过 `PluginHost` 激活、校验、租约和取消。旧 Shell 动词另需 `Process`，不允许以 Shell 权限绕过截图门禁。

`Images.SelectRegionAsync` 仍提供有界 BGRA32 选区；OCR 插件使用它而非旧 OCR 接口，避免递归。网络识别与界面均归插件，配置只在用户保存时写入插件数据目录。旧配置详见[配置兼容](config-compatibility.md)。

## 快捷搜索插件

快捷搜索动作使用 `starpie.plugin.quicksearch.show`。旧系统插件的引用先迁移为原生 `System`，其中的历史搜索预设仍转交该独立插件。插件缺失或禁用时，原轮盘槽位保留。新的绑定从“插件动作”选择。应用选择器继续使用宿主的程序目录，搜索窗口与文件索引由独立官方插件负责。用户选择本地磁盘或目录后，插件在后台建库，并自行跟踪文件变动。所选目录与新窗口偏好保存在插件私有数据中。

## 更新与插件源测速

宿主更新页和插件市场各自保留所选来源。宿主更新页比较 GitHub 和 AtomGit。插件市场比较下拉菜单中的五条固定线路：AtomGit、GitHub 官方直连和三条下载代理。点击「测试延迟」后显示各线路完成元数据请求与校验所用的毫秒数；请求失败时显示 HTTP 状态或连接、超时、TLS 等原因。这个数值衡量元数据响应时间。手动测速不会保存目录、改变所选来源或安装插件。

显式选择「自动选择最快可用源」后，检查更新会合并可用来源的发行标签，保留镜像缺少的历史版本。插件刷新会优先选取生成时间较新的兼容目录，时间相同时选较快的来源。安装仍须验证所选包的身份、大小和 SHA-256。手选插件线路时，发现目录和下载包均走所选线路；自动模式允许从其他可用线路获取具有相同身份、版本、文件地址、大小及 SHA-256 的包。宿主发行 API 限流时可向同一平台读取公开标签，并查验该标签的校验清单；此时按正式版与预览版分别从最近三个标签中查找一个可验证版本，回退列表可能少于完整 API 所列数量。切换页面只读取本地状态。若已同时启用宿主自动检查更新与自动选源，原有的启动更新检查也会按此偏好选择来源。
