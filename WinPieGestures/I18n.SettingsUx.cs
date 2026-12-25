namespace WinPieGestures;

public static partial class I18n
{
    private static void RegisterSettingsUxStrings(Action<string, string, string?, string?, string?> add)
    {
        // Mode labels (Simple / Pro rebranded in UI copy without changing persisted values)
        add("SettingsUxModeSimple", "标准模式", "標準模式", "Standard", "標準モード");
        add("SettingsUxModeExpert", "专家模式", "專家模式", "Expert", "エキスパート");
        add("SettingsUxBottomNote", "已启用即时自动保存，所有修改立即生效并持久化至硬盘。", "已啟用即時自動儲存，所有修改立即生效並持久化至硬碟。", "Instant auto-save is active. Changes apply and persist immediately.", "即時自動保存が有効です。変更はすぐに適用・保存されます。");

        // Topbar Undo / Redo
        add("SettingsUxUndo", "撤销", "復原", "Undo", "元に戻す");
        add("SettingsUxRedo", "重做", "重做", "Redo", "やり直す");

        // Trigger feel presets & pipeline
        add("SettingsUxFeelPresetsTitle", "一键手感预设", "一鍵手感預設", "Feel presets", "操作感プリセット");
        add("SettingsUxPresetFast", "快划极速", "快劃極速", "Fast flick", "クイック");
        add("SettingsUxPresetFastDesc", "低阈值 · 快速响应", "低閾值 · 快速回應", "Low threshold · instant", "低しきい値・高速");
        add("SettingsUxPresetBalanced", "稳健防误触", "穩健防誤觸", "Balanced", "バランス");
        add("SettingsUxPresetBalancedDesc", "推荐默认 · 滑动长按", "推薦預設 · 滑動長按", "Default · drag & hold", "標準・スライド＆長押し");
        add("SettingsUxPresetPinned", "定格点选", "定格點選", "Pinned click", "固定クリック");
        add("SettingsUxPresetPinnedDesc", "唤出停留 · 方向键选", "喚出停留 · 方向鍵選", "Stay open · arrow keys", "表示維持・矢印キー");

        add("SettingsUxPipelineTitle", "规则判定优先级", "規則判定優先順序", "Rule priority flow", "ルール判定の優先順位");
        add("SettingsUxPipeStep1", "1. 准入名单与全屏", "1. 准入名單與全螢幕", "1. Scope & fullscreen", "1. 対象範囲と全画面");
        add("SettingsUxPipeStep1Desc", "先判断当前程序能否呼出", "先判斷目前程式能否呼出", "Check if the wheel can open", "ホイール起動の可否を判定");
        add("SettingsUxPipeStep2", "2. 专属唤醒键", "2. 專屬喚醒鍵", "2. App trigger key", "2. アプリ専用キー");
        add("SettingsUxPipeStep2Desc", "未绑定则回退至全局键", "未綁定則回退至全域鍵", "Fallback to global trigger", "未設定なら共通キーを使用");
        add("SettingsUxPipeStep3", "3. 匹配专属方案", "3. 符合專屬方案", "3. Profile match", "3. プロファイル選択");
        add("SettingsUxPipeStep3Desc", "否则显示 Global 默认", "否則顯示 Global 預設", "Fallback to Global default", "未一致なら Global を表示");
        add("SettingsUxGoToProfiles", "前往轮盘动作", "前往輪盤動作", "Open Wheel Actions", "ホイール操作へ");

        add("SettingsUxTriggerSimpleHint", "已收起死区、外甩、边缘防溢出及独立手势等低频微调项；搜索仍可直达。", "已收起死區、外甩、邊緣防溢出及獨立手勢等低頻微調項；搜尋仍可直達。", "Advanced tuning (deadzone, escape, edge clamp, gestures) is tucked into Expert mode. Search still reaches everything.", "詳細調整（デッドゾーン、外振り、端補正、ジェスチャー）はエキスパートで表示します。検索からはいつでも開けます。");
        add("SettingsUxSwitchToExpert", "切换至专家模式", "切換至專家模式", "Switch to Expert", "エキスパートに切替");

        // Appearance link banner & section filters
        add("SettingsUxApStructureLink", "当前结构：{0}", "目前結構：{0}", "Active layout: {0}", "現在の構成: {0}");
        add("SettingsUxApEditRings", "去轮盘动作改环数", "去輪盤動作改環數", "Edit rings", "リング数を編集");
        add("SettingsUxApFilterAll", "全部", "全部", "All", "すべて");
        add("SettingsUxApFilterTheme", "主题配色", "主題配色", "Theme", "テーマ");
        add("SettingsUxApFilterGeo", "几何尺寸", "幾何尺寸", "Geometry", "サイズ");
        add("SettingsUxApFilterLayout", "排版与核心", "排版與核心", "Layout & core", "配置と中心");
        add("SettingsUxApFilterMotion", "动效与指示器", "動效與指示器", "Motion & guides", "動きとガイド");
        add("SettingsUxApAnimSpeed", "高亮过渡动效速度", "高亮過渡動效速度", "Transition speed", "アニメーション速度");
        add("SettingsUxApAnimHint", "与触发设置中的动效时长共用同一配置源。", "與觸發設定中的動效時長共用同一設定來源。", "Shared with the trigger transition duration setting.", "トリガー側のアニメーション設定と同じ項目です。");
        add("SettingsUxApSimpleHint", "已收起二级独立配色、链式父节点及徽标指示器等进阶外观项。", "已收起二級獨立配色、鏈式父節點及徽章指示器等進階外觀項。", "Secondary palette, portal markers and layer badges are tucked into Expert mode.", "サブ配色、親マーカー、切替バッジはエキスパートで表示します。");

        // Studio Ring Control Bar
        add("SettingsUxRingCenter", "中心", "中心", "Core", "中心");
        add("SettingsUxRingLabel", "{0}环", "{0}環", "Ring {0}", "{0}段");
        add("SettingsUxRingOff", "关", "關", "Off", "オフ");
        add("SettingsUxRingExpandExt", "+ 扩展 3–5 环", "+ 擴展 3–5 環", "+ Rings 3–5", "+ 3–5段");
        add("SettingsUxRingBarTip", "点击环层胶囊快速切换或一键启用；点击已启用外环右侧 ✕ 可关闭并隐藏该环及更高环（保留数据，支持撤销）", "點擊環層膠囊快速切換或一鍵啟用；點擊已啟用外環右側 ✕ 可關閉並隱藏該環及更高環（保留資料，支援復原）", "Click any ring pill to jump or enable; click ✕ on an outer ring to close and hide it & higher rings (data preserved & undoable)", "リングを押して切替・有効化。有効な外段の ✕ でその段以降を閉じて非表示にします（データ保持・元に戻せます）");
        add("SettingsUxRingCloseTip", "关闭并隐藏 {0} 环及更高环的画布显示与配置（已配置数据将保留，可随时恢复或撤销）", "關閉並隱藏 {0} 環及更高環的畫布顯示與設定（已設定資料將保留，可隨時恢復或復原）", "Close and hide Ring {0} and outer rings from canvas (configured slots are preserved & undoable)", "{0}段以降をキャンバスから閉じて非表示にします（設定内容は保持され、元に戻せます）");
        add("SettingsUxRingDisableFixed", "收起此环", "收起此環", "Trim ring", "この段を閉じる");
        add("SettingsUxRingDropTip", "可从左侧「动作库」拖入扇区 · Shift 拖至 1 环可追加为 2 环", "可從左側「動作庫」拖入扇區 · Shift 拖至 1 環可追加為 2 環", "Drag from Actions Library onto sectors · Hold Shift on Ring 1 to add child", "左のライブラリからドロップ可・Shift+1段で子項目追加");

        // Rail mode switch & Action Catalog
        add("SettingsUxRailProfiles", "方案库", "方案庫", "Profiles", "プロファイル");
        add("SettingsUxRailCatalog", "动作库", "動作庫", "Library", "ライブラリ");
        add("SettingsUxOpenCatalogBtn", "动作库拖放", "動作庫拖放", "Drag library", "ライブラリ");
        add("SettingsUxCatApps", "软件程序", "軟體程式", "Apps", "アプリ");
        add("SettingsUxCatHotkeys", "快捷键", "快捷鍵", "Hotkeys", "ショートカット");
        add("SettingsUxCatSystem", "系统功能", "系統功能", "System", "システム");
        add("SettingsUxCatControl", "系统控制", "系統控制", "Control", "制御");
        add("SettingsUxCatPlugins", "插件动作", "外掛動作", "Plugins", "プラグイン");

        add("SettingsUxCatSearchHint", "检索全部软件、拼音或路径…", "搜尋全部軟體、拼音或路徑…", "Search all apps, pinyin or path…", "アプリ名・パスで検索…");
        add("SettingsUxCatSearchBtnTip", "立即搜索", "立即搜尋", "Search now", "検索");
        add("SettingsUxSrcAll", "全部", "全部", "All", "すべて");
        add("SettingsUxSrcStart", "开始菜单", "開始功能表", "Start", "スタート");
        add("SettingsUxSrcDesktop", "桌面应用", "桌面應用", "Desktop", "デスクトップ");
        add("SettingsUxSrcStore", "商店系统", "商店系統", "Store & Sys", "ストア・標準");
        add("SettingsUxSrcPortable", "便携", "可攜", "Portable", "ポータブル");
        add("SettingsUxCatScanTip", "重新扫描软件目录缓存", "重新掃描軟體目錄快取", "Rescan program catalog", "アプリ一覧を再スキャン");
        add("SettingsUxCatScanning", "正在检索软件目录...", "正在搜尋軟體目錄...", "Scanning programs...", "アプリを検索中...");
        add("SettingsUxCatCountFmt", "共 {0} 项", "共 {0} 項", "{0} total", "全 {0} 件");
        add("SettingsUxCatCountFilteredFmt", "{0} / {1} 项", "{0} / {1} 項", "{0} / {1}", "{0} / {1} 件");
        add("SettingsUxCatEmpty", "没有匹配的动作项", "沒有符合的動作項", "No matching items", "一致する項目はありません");
        add("SettingsUxCatPluginsEmpty", "暂无已启用插件动作；打开「插件与扩展」后可在此拖放。", "暫無已啟用外掛動作；開啟「外掛與擴充」後可在此拖放。", "No enabled plugin actions yet. Enable plugins first to drag them here.", "有効なプラグイン操作はありません。「プラグイン」で有効化してください。");

        add("SettingsUxCustomHkTitle", "自定义快捷键直拖", "自訂快捷鍵直拖", "Custom hotkey (drag)", "カスタムキー（ドラッグ）");
        add("SettingsUxCustomHkKeysPh", "如 Ctrl+Shift+T", "如 Ctrl+Shift+T", "e.g. Ctrl+Shift+T", "例: Ctrl+Shift+T");
        add("SettingsUxCustomHkNamePh", "显示名", "顯示名", "Label", "表示名");
        add("SettingsUxCustomHkEmpty", "请先输入组合键", "請先輸入組合鍵", "Enter a shortcut first", "先にキーを入力してください");

        add("SettingsUxCatAddedBadge", "已配", "已配", "Added", "配置済");
        add("SettingsUxCatQuickAddTip", "顺次填入当前环", "順次填入目前環", "Fill current slot & advance", "現在の枠に入れて次へ");
        add("SettingsUxCatCheckTip", "勾选以批量填入", "勾選以批次填入", "Select for batch fill", "一括配置用に選択");
        add("SettingsUxCatSelectedFmt", "已选 {0} 项", "已選 {0} 項", "{0} selected", "{0} 件選択中");
        add("SettingsUxCatBatchFill", "一键填入当前环", "一鍵填入目前環", "Fill current ring", "現在の段へ一括配置");
        add("SettingsUxCatClearSel", "清空", "清空", "Clear", "クリア");
        add("SettingsUxCatDragHint", "按住拖入画布扇区 · Shift 拖至 1 环追加 2 环", "按住拖入畫布扇區 · Shift 拖至 1 環追加 2 環", "Drag to sector · Shift on Ring 1 adds child", "ドラッグして配置・Shift+1段で子追加");

        add("SettingsUxDropReplace", "放置「{0}」→ {1}", "放置「{0}」→ {1}", "Drop \"{0}\" → {1}", "「{0}」を配置 → {1}");
        add("SettingsUxDropAppendChild", "追加「{0}」→ {1} 的 2 环子项", "追加「{0}」→ {1} 的 2 環子項", "Add \"{0}\" → Ring 2 of {1}", "「{0}」を追加 → {1} の子項目");
        add("SettingsUxDropDone", "已配置「{0}」→ {1}", "已配置「{0}」→ {1}", "Assigned \"{0}\" → {1}", "設定完了: 「{0}」→ {1}");
        add("SettingsUxBatchDone", "已批量填入 {0} 项 → {1}（可撤销）", "已批次填入 {0} 項 → {1}（可復原）", "Filled {0} items → {1} (undoable)", "{0} 件を {1} に一括配置しました（元に戻す可）");
        add("SettingsUxRingFullSub", "当前扇区 2 环子项已达上限", "目前扇區 2 環子項已達上限", "Submenu slot limit reached", "子項目の上限に達しています");

        // Search entries
        add("SettingsUxSearchCatalog", "动作素材库（检索程序直拖 / 批量配盘）", "動作素材庫（搜尋程式直拖 / 批次配盤）", "Actions Library (drag programs / batch fill)", "アクションライブラリ（ドラッグ配置・一括）");
        add("SettingsUxSearchCatalogWords", "拖拽 拖放 批量 快速 动作库 素材 软件 检索 快捷键 系统控制", "拖曳 拖放 批次 快速 動作庫 素材 軟體 搜尋 快捷鍵 系統控制", "drag drop batch quick library catalog apps programs hotkeys", "ドラッグ ドロップ 一括 ライブラリ アプリ 検索 ショートカット");
        add("SettingsUxSearchRingBar", "1–5 环快捷控制条", "1–5 環快捷控制條", "Rings 1–5 quick control bar", "1〜5段クイックバー");
        add("SettingsUxSearchRingBarWords", "环层 固定整圈 多级 开关 扩展", "環層 固定整圈 多級 開關 擴展", "rings fixed multi tier levels toggle", "段 固定 多段 切替 拡張");

        // Undo descriptions
        add("SettingsUxTxCatalogDrop", "从动作库拖入", "從動作庫拖入", "Catalog drop", "ライブラリ配置");
        add("SettingsUxTxCatalogBatch", "从动作库批量填入", "從動作庫批次填入", "Catalog batch fill", "ライブラリ一括配置");
        add("SettingsUxTxRingActivate", "启用扩展环", "啟用擴展環", "Enable extended ring", "拡張段を有効化");
        add("SettingsUxTxRingTrim", "收起扩展环", "收起擴展環", "Trim extended ring", "拡張段を閉じる");
    }
}
