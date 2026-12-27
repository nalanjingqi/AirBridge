(() => {
  'use strict';

  const STORAGE_TOKEN_KEY = 'airbridge_token_v1';
  const STORAGE_THEME_KEY = 'airbridge_theme_v1';
  const STORAGE_LANG_KEY = 'airbridge_lang_v1';
  const STORAGE_SKIP_DUP_KEY = 'airbridge_skip_dup_v1';
  const STORAGE_VERIFY_HASH_KEY = 'airbridge_verify_hash_v1';
  const STORAGE_BACKUP_KEYS = 'airbridge_backup_keys_v1';
  const MAX_LOCAL_BACKUP_KEYS = 5000;
  const DEFAULT_CHUNK_SIZE = 8 * 1024 * 1024;
  const IOS_MAX_CHUNK_SIZE = 1 * 1024 * 1024; // 1 MB chunks keep iOS Safari RAM tiny & stream smoothly over WS/HTTP
  const MAX_CHUNK_RETRIES = 12;
  const STALL_TIMEOUT_MS = 6000;              // 6s zero-progress watchdog -> auto self-heal before user notices!
  const RESPONSE_WAIT_TIMEOUT_MS = 8000;      // 8s max wait for server JSON ACK after bytes leave browser
  const CHUNK_READ_TIMEOUT_MS = 6000;         // Max time to materialize a Blob slice into an ArrayBuffer
  const API_FETCH_TIMEOUT_MS = 10000;         // Timeout for /init, /status, /complete so they never hang forever
  const DIRECT_FALLBACK_MAX_BYTES = 1024 * 1024 * 1024; // Up to 1 GB can auto-fallback to byte-0 direct stream
  const MAX_PARALLEL_SMALL_FILES = 3;
  const IS_IOS = /iPhone|iPad|iPod/i.test(navigator.userAgent) ||
    (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);
  const MAX_PARALLEL_CHUNKS = IS_IOS ? 2 : 3;
  const LARGE_FILE_THRESHOLD = 32 * 1024 * 1024; // >= 32 MB uses dedicated chunk workers

  const I18N = {
    zh: {
      pageTitle: 'AirBridge · 局域网极速互传',
      langShort: '中文',
      langFull: '简体中文',
      themeTip: '切换深浅色',
      statusConnecting: '正在连接电脑...',
      statusPaired: '已配对 · {0}',
      statusDirect: '局域网直连 · {0}',
      statusFailed: '连接失败，请确认与电脑在同一 Wi-Fi',
      wsConnecting: '连接中',
      wsOnline: '直连就绪',
      wsOffline: '已断开',
      wsReconnecting: '重连中',
      sendTitle: '发送到 Windows',
      heroCapFull: '3 路并发极速直传 · 无单文件上限 · 可用 {0}{1}',
      heroCapFallback: '3 路并发加速 · 支持 10GB+ 跨重启断点续传',
      pickMedia: '相册照片 / 视频',
      pickMediaHint: '原画质批量多选',
      pickFiles: '文件 / iCloud',
      pickFilesHint: '文档、压缩包等',
      pickFolder: '传整个文件夹',
      backedCount: '已备 {0}',
      resetBackup: '重置',
      resetBackupTip: '清除已备份防重记录',
      verifyHash: 'SHA-256 校验',
      verifyHashTip: '上传完成后自动校验 SHA-256 哈希确保文件 100% 比特无损',
      skipDup: '增量防重',
      skipDupTip: '自动跳过已经备份到 Windows 的重复照片/文件',
      clearDone: '清理已完成',
      receivedHeader: '电脑已接收',
      receivedCount: '{0} 个文件',
      receivedSearchPh: '搜索电脑已接收的历史文件...',
      receivedEmptyTitle: '准备就绪',
      receivedEmptySub: '点选上方相册或文件，支持 3 路并发、SHA-256 校验与跨重启断点续传',
      receivedNoMatchTitle: '没有匹配的文件记录',
      receivedNoMatchSub: '换个关键词试试看',
      savedBadge: '已保存',
      receiveTitle: '来自 Windows 的文件',
      receiveSub: '拖入电脑窗口的文件与文件夹会秒级同步到这里',
      viewGrid: '宫格',
      viewList: '列表',
      btnSelect: '多选',
      btnDone: '完成',
      zipAll: '打包全部',
      selectedCount: '已选 {0} 项',
      selectAll: '全选',
      deselectAll: '取消全选',
      zipSelected: '打包下载已选',
      sharedEmptyTitle: '电脑端暂未分享文件',
      sharedEmptySub: '在电脑拖入文件、右键菜单发送或 Ctrl+V 贴截图即可秒现',
      folderSub: '文件夹 · {0} 个文件 · 共 {1}',
      fileSub: '{0} · 已下载 {1} 次',
      gridFolderMeta: '{0} 文件 · ',
      btnView: '查看',
      btnZip: '打包',
      btnZipDownload: '打包下载',
      btnPreview: '预览',
      btnPlay: '播放',
      btnDownload: '下载',
      btnDownloadSave: '下载保存',
      libraryTitle: 'Windows 随身资料库',
      librarySub: '反向浏览电脑授权目录 · 在线播视频与预览文档',
      libraryDefaultName: '资料库',
      zipCurrentDir: '打包此目录',
      librarySearchPh: '搜索当前目录及子文件夹中的文件...',
      libraryEmptyTitle: '电脑暂未授权资料库目录',
      libraryEmptySub: '在 Windows 版 AirBridge 的「资料库」页添加电影、文档或相册文件夹即可浏览',
      libTruncHint: '（仅显示前部分结果）',
      libSearchSummary: '搜索「{0}」找到 {1} 项{2}',
      libBrowseSummary: '共 {0} 项 · 在线串流播放与原文件下载{1}',
      libDirEmptyTitle: '此文件夹为空',
      libDirEmptySub: '点击上方路径可返回上一级',
      libNoMatchTitle: '没有匹配的文件',
      libNoMatchSub: '换个关键词试试看',
      libReadErrTitle: '无法读取该目录',
      libReadErrSub: '请确认 Windows 上该文件夹仍然存在且可访问',
      libFolder: '文件夹',
      libFolderEnter: '文件夹 · 点击进入浏览',
      libOpenDir: '打开目录',
      libEnter: '进入',
      libRootName: '根目录',
      clipTitle: '剪贴板与截图互传',
      clipAutoSync: '电脑自动同步中',
      textInputPh: '粘贴链接、验证码、笔记，或直接粘贴截屏图片发到电脑...',
      btnPasteText: '粘贴文字',
      btnSendShot: '发截图/图片',
      btnSendToPc: '发送到电脑',
      liveHistory: '实时记录',
      textCount: '{0} 条',
      textEmptyTitle: '暂无文字消息',
      textEmptySub: '支持 Windows 与 iPhone 之间双向实时同步文字与截图',
      fromWindows: '来自 Windows',
      btnCopy: '复制',
      btnDelete: '删除',
      shortcutTitle: 'iOS 快捷指令（类 AirDrop 一键发送）',
      shortcutSub: '配置一次，即可从相册 / 文件「共享菜单」直接发送给电脑',
      shortcutFileLabelMdns: '文件直传接口 URL（固定域名 {0}，电脑换 IP 不失效）',
      shortcutFileLabelIp: '文件直传接口 URL（建议在电脑端开启「固定域名」与「固定连接码」）',
      copyFileUrl: '复制文件接口地址',
      shortcutTextLabel: '剪贴板 / 文字直传接口 URL',
      copyTextUrl: '复制文字接口地址',
      step1: '打开 iPhone 自带 <strong>快捷指令</strong> App，点击右上角 <strong>+</strong> 新建，命名为「传到 Windows」。',
      step2: '点底部信息图标 <strong>ⓘ</strong>，开启 <strong>「在共享表单中显示」</strong>（接受：任何内容）。',
      step3: '添加操作 <strong>「获取 URL 内容」</strong>：URL 填入上方文件接口，方法选 <strong>POST</strong>，请求体选 <strong>表单</strong>，添加「文件」字段（键名填 <code>file</code>，值选 <strong>快捷指令输入</strong>）。',
      step4: '（可选）添加 <strong>「显示通知」</strong>，内容选上一步结果，发送完立刻弹出保存成功提示。',
      pwaTitle: '添加到 iPhone 主屏幕',
      pwaDesc: '在 Safari 底部点击 <strong>分享按钮</strong> → 选择 <strong>「添加到主屏幕」</strong>，即可在桌面生成独立 AirBridge 图标，全屏打开更像原生 App。',
      dockSend: '发电脑',
      dockReceive: '收文件',
      dockLibrary: '资料库',
      dockClip: '剪贴板',
      dockShortcut: '快捷',
      pinTitle: '输入 6 位安全码',
      pinSub: '查看 Windows 上 AirBridge 窗口显示的 6 位数字，或用相机扫码免输。',
      pinConnect: '连接 Windows',
      pinErrShort: '请输入 6 位数字安全码',
      pinErrWrong: '安全码不正确',
      pinErrChanged: '安全码已变更或失效，请重新输入',
      pinErrNet: '无法连接到电脑，请检查 Wi-Fi',
      btnClose: '关闭',
      previewHint: '长按图片可保存 · 双击缩放 · 左右滑切换',
      downloadOriginal: '下载原文件',
      wsReconnectTip: '点击刷新并重连',
      ptrPull: '下拉刷新',
      ptrRelease: '松手立即刷新',
      ptrLoading: '正在同步...',
      ptrDone: '已同步 ✓',
      pauseAll: '全部暂停',
      resumeAll: '全部继续',
      retryFailed: '重试失败',
      btnClearText: '清空',
      charCountFmt: '{0} 字',
      dropPortalTitle: '松开即可极速传到 Windows',
      dropPortalSub: '支持多文件与整个文件夹原结构上传',
      shortcutBtnTip: 'iOS 快捷指令与添加到主屏幕',
      sendOptionsTitle: '传输选项',
      optSummaryNone: '标准极速',
      toastRefreshed: '连接与列表已刷新',
      toastPausedAll: '已暂停全部传输任务',
      toastResumedAll: '已继续传输队列',
      toastRetryingFailed: '正在重试 {0} 个失败任务',
      quickCopyTitle: '来自 Windows 剪贴板',
      quickCopyBtn: '一键复制',
      folderModalTitleFmt: '{0}（{1} 个文件）',
      folderModalEmpty: '该文件夹为空',
      folderModalErr: '无法读取文件夹列表',
      queueUploadingTitle: '正在极速传输 ({0}/{1})',
      queueTitlePaused: '传输队列 ({0}/{1})',
      queueTitleDone: '已完成 ({0}/{1})',
      queueSubPaused: '有 {0} 项可点击「继续」断点恢复',
      queueSubDone: '共传输 {0}',
      queueBadgePending: '待续传',
      queueBadgeDone: '已完成',
      etaSec: '{0}秒',
      etaMinSec: '{0}分{1}秒',
      etaHrMin: '{0}小时{1}分',
      etaRemain: ' · 剩余 {0}',
      etaShort: ' · 剩 {0}',
      tagWake: ' · 防熄屏',
      tagParallelFiles: ' · {0}路并发',
      tagParallelChunks: ' · 3路分片并发',
      stResumeWait: '等待断点续传',
      stQueued: '排队等待',
      stAwaitingConfirm: '等待 Windows 弹窗确认接收...',
      stReadingChunk: '读取分片 {0}/{1}…',
      stRetryingChunk: '重连分片 {0}/{1} (第{2}次)…',
      stFallbackDirect: '切换直传通道…',
      stVerifyingHash: '校验完整性…',
      stPaused: '已暂停 ({0}%)',
      stSavedPc: '已保存到 Windows',
      btnCancel: '取消',
      btnPause: '暂停',
      btnResume: '继续',
      toastThemeDark: '已切换深色模式',
      toastThemeLight: '已切换浅色模式',
      toastLangSwitched: '已切换语言：{0}',
      toastCopied: '已复制到剪贴板',
      copiedCheck: '已复制 ✓',
      toastCopyFail: '复制失败，请长按手动复制',
      toastConnected: '已连接到 Windows',
      toastKicked: '已被 Windows 主机断开连接',
      toastSkipAll: '已全部跳过：所选 {0} 个文件均已备份',
      toastSkipSome: '已跳过 {0} 个已备份文件，开始传输 {1} 个新增文件',
      toastResumed: '已从 {0}% 断点续传：{1}',
      toastSavedHash: '已保存并校验通过 (SHA-256 ✓)：{0}',
      toastSaved: '已保存：{0}',
      toastSendingShot: '正在发送截图到电脑...',
      toastShotSent: '截图已发到 Windows：{0}',
      toastShotFail: '发送截图失败',
      toastSkipOn: '已开启相册增量防重：自动跳过已备份文件',
      toastSkipOff: '已关闭增量防重',
      toastHashOn: '已开启端到端 SHA-256 完整性校验',
      toastHashOff: '已关闭前端 SHA-256 校验',
      toastBackupReset: '已重置增量备份防重记录',
      toastDeleteFail: '删除失败',
      toastPasteHint: '请轻点输入框并粘贴内容',
      toastEnterText: '请输入要发送的文字',
      toastTextSent: '已发送到 Windows',
      toastTextFail: '发送失败，请重试',
      errUnauth: '未授权，请重新验证',
      errInterrupted: '传输中断',
      errInitFail: '初始化上传失败 ({0})',
      errChunkFail: '分片上传失败，可点「继续」断点续传',
      errCompleteFail: '合并保存失败',
      errStall: '连接卡顿，自动重连续传',
      errServer: '服务器返回 {0}',
      errNetLost: '网络连接中断',
      errAborted: '已暂停或取消',
      shotDefaultPrefix: 'iPhone截图_',
      timeLocale: 'zh-CN',
    },
    en: {
      pageTitle: 'AirBridge · Instant LAN Transfer',
      langShort: 'EN',
      langFull: 'English',
      themeTip: 'Toggle light / dark theme',
      statusConnecting: 'Connecting to PC...',
      statusPaired: 'Paired · {0}',
      statusDirect: 'LAN Direct · {0}',
      statusFailed: 'Connection failed — check same Wi-Fi',
      wsConnecting: 'Connecting',
      wsOnline: 'Connected',
      wsOffline: 'Offline',
      wsReconnecting: 'Reconnecting',
      sendTitle: 'Send to Windows',
      heroCapFull: '3-way parallel LAN · Unlimited size · {0} free{1}',
      heroCapFallback: '3-way parallel boost · 10GB+ resumable transfer',
      pickMedia: 'Photos / Videos',
      pickMediaHint: 'Original quality batch',
      pickFiles: 'Files / iCloud',
      pickFilesHint: 'Docs, archives & more',
      pickFolder: 'Send Folder',
      backedCount: 'Backed {0}',
      resetBackup: 'Reset',
      resetBackupTip: 'Clear incremental backup history',
      verifyHash: 'SHA-256 Verify',
      verifyHashTip: 'Verify SHA-256 hash after upload for 100% bit integrity',
      skipDup: 'Skip Duplicates',
      skipDupTip: 'Automatically skip photos/files already backed up to Windows',
      clearDone: 'Clear Done',
      receivedHeader: 'Received on PC',
      receivedCount: '{0} files',
      receivedSearchPh: 'Search files received on PC...',
      receivedEmptyTitle: 'Ready to Send',
      receivedEmptySub: 'Pick photos or files above — 3-way parallel, SHA-256 verified & resumable',
      receivedNoMatchTitle: 'No matching files',
      receivedNoMatchSub: 'Try another search keyword',
      savedBadge: 'Saved',
      receiveTitle: 'From Windows',
      receiveSub: 'Files & folders dropped on PC appear here instantly',
      viewGrid: 'Grid',
      viewList: 'List',
      btnSelect: 'Select',
      btnDone: 'Done',
      zipAll: 'ZIP All',
      selectedCount: '{0} selected',
      selectAll: 'Select All',
      deselectAll: 'Deselect All',
      zipSelected: 'ZIP Selected',
      sharedEmptyTitle: 'No shared files yet',
      sharedEmptySub: 'Drop files, right-click to send, or press Ctrl+V on Windows',
      folderSub: 'Folder · {0} files · {1}',
      fileSub: '{0} · {1} downloads',
      gridFolderMeta: '{0} files · ',
      btnView: 'Browse',
      btnZip: 'ZIP',
      btnZipDownload: 'Download ZIP',
      btnPreview: 'Preview',
      btnPlay: 'Play',
      btnDownload: 'Save',
      btnDownloadSave: 'Download',
      libraryTitle: 'Windows Library',
      librarySub: 'Browse authorized PC folders · Stream video & preview docs',
      libraryDefaultName: 'Library',
      zipCurrentDir: 'ZIP Folder',
      librarySearchPh: 'Search current folder & subfolders...',
      libraryEmptyTitle: 'No authorized library folders',
      libraryEmptySub: 'Add movie, photo, or document folders in Windows AirBridge → Library',
      libTruncHint: ' (showing top matches)',
      libSearchSummary: 'Search "{0}": {1} items{2}',
      libBrowseSummary: '{0} items · Stream & download originals{1}',
      libDirEmptyTitle: 'Folder is empty',
      libDirEmptySub: 'Tap breadcrumbs above to go back',
      libNoMatchTitle: 'No matching files',
      libNoMatchSub: 'Try another keyword',
      libReadErrTitle: 'Unable to read folder',
      libReadErrSub: 'Ensure this folder still exists and is accessible on Windows',
      libFolder: 'Folder',
      libFolderEnter: 'Folder · Tap to open',
      libOpenDir: 'Open Folder',
      libEnter: 'Open',
      libRootName: 'Root',
      clipTitle: 'Clipboard & Screenshots',
      clipAutoSync: 'PC Auto-Syncing',
      textInputPh: 'Paste links, OTP codes, notes, or screenshot images to send to PC...',
      btnPasteText: 'Paste Text',
      btnSendShot: 'Send Photo/Shot',
      btnSendToPc: 'Send to PC',
      liveHistory: 'Live History',
      textCount: '{0} items',
      textEmptyTitle: 'No clipboard items yet',
      textEmptySub: 'Real-time two-way text & screenshot sync between Windows and iPhone',
      fromWindows: 'From Windows',
      btnCopy: 'Copy',
      btnDelete: 'Delete',
      shortcutTitle: 'iOS Shortcuts (AirDrop-like 1-Tap Send)',
      shortcutSub: 'Configure once to send straight from the iOS Share Sheet',
      shortcutFileLabelMdns: 'File Upload URL (fixed {0}, survives PC IP changes)',
      shortcutFileLabelIp: 'File Upload URL (enable fixed domain & PIN on PC for best results)',
      copyFileUrl: 'Copy File Endpoint URL',
      shortcutTextLabel: 'Clipboard / Text Endpoint URL',
      copyTextUrl: 'Copy Text Endpoint URL',
      step1: 'Open Apple <strong>Shortcuts</strong>, tap <strong>+</strong>, and name it "Send to Windows".',
      step2: 'Tap <strong>ⓘ</strong> at the bottom and enable <strong>"Show in Share Sheet"</strong> (Receive: Any).',
      step3: 'Add <strong>"Get Contents of URL"</strong>: paste File URL, Method <strong>POST</strong>, Body <strong>Form</strong>, add File field (Key <code>file</code>, Value <strong>Shortcut Input</strong>).',
      step4: '(Optional) Add <strong>"Show Notification"</strong> using the response for instant save confirmation.',
      pwaTitle: 'Add to iPhone Home Screen',
      pwaDesc: 'In Safari, tap the <strong>Share</strong> button → <strong>"Add to Home Screen"</strong> for a full-screen native-like AirBridge icon.',
      dockSend: 'Send',
      dockReceive: 'Receive',
      dockLibrary: 'Library',
      dockClip: 'Clip',
      dockShortcut: 'Shortcut',
      pinTitle: 'Enter 6-Digit PIN',
      pinSub: 'Check the 6-digit PIN shown in AirBridge on Windows, or scan the QR code.',
      pinConnect: 'Connect to Windows',
      pinErrShort: 'Please enter the 6-digit PIN',
      pinErrWrong: 'Incorrect PIN',
      pinErrChanged: 'PIN changed or expired — please re-enter',
      pinErrNet: 'Cannot reach PC — check Wi-Fi',
      btnClose: 'Close',
      previewHint: 'Long-press save · Double-tap zoom · Swipe next',
      downloadOriginal: 'Download Original',
      wsReconnectTip: 'Tap to refresh & reconnect',
      ptrPull: 'Pull to refresh',
      ptrRelease: 'Release to refresh',
      ptrLoading: 'Syncing...',
      ptrDone: 'Synced ✓',
      pauseAll: 'Pause All',
      resumeAll: 'Resume All',
      retryFailed: 'Retry Failed',
      btnClearText: 'Clear',
      charCountFmt: '{0} chars',
      dropPortalTitle: 'Drop to Send to Windows',
      dropPortalSub: 'Supports multiple files & full folder trees',
      shortcutBtnTip: 'iOS Shortcuts & Home Screen',
      sendOptionsTitle: 'Transfer Options',
      optSummaryNone: 'Standard Fast',
      toastRefreshed: 'Refreshed & synced',
      toastPausedAll: 'Paused all active transfers',
      toastResumedAll: 'Resumed transfer queue',
      toastRetryingFailed: 'Retrying {0} failed transfer(s)',
      quickCopyTitle: 'From Windows Clipboard',
      quickCopyBtn: 'Copy Now',
      folderModalTitleFmt: '{0} ({1} files)',
      folderModalEmpty: 'This folder is empty',
      folderModalErr: 'Failed to load folder contents',
      queueUploadingTitle: 'Transferring ({0}/{1})',
      queueTitlePaused: 'Transfer Queue ({0}/{1})',
      queueTitleDone: 'Completed ({0}/{1})',
      queueSubPaused: '{0} item(s) paused — tap Resume to continue',
      queueSubDone: 'Transferred {0} total',
      queueBadgePending: 'Paused',
      queueBadgeDone: 'Done',
      etaSec: '{0}s',
      etaMinSec: '{0}m {1}s',
      etaHrMin: '{0}h {1}m',
      etaRemain: ' · {0} left',
      etaShort: ' · {0} left',
      tagWake: ' · Keep-Awake',
      tagParallelFiles: ' · {0}x parallel',
      tagParallelChunks: ' · 3x chunk parallel',
      stResumeWait: 'Waiting to resume',
      stQueued: 'Queued',
      stAwaitingConfirm: 'Waiting for Windows approval...',
      stReadingChunk: 'Reading part {0}/{1}…',
      stRetryingChunk: 'Retrying part {0}/{1} (#{2})…',
      stFallbackDirect: 'Switching to direct stream…',
      stVerifyingHash: 'Verifying integrity…',
      stPaused: 'Paused ({0}%)',
      stSavedPc: 'Saved to Windows',
      btnCancel: 'Cancel',
      btnPause: 'Pause',
      btnResume: 'Resume',
      toastThemeDark: 'Switched to Dark mode',
      toastThemeLight: 'Switched to Light mode',
      toastLangSwitched: 'Language switched: {0}',
      toastCopied: 'Copied to clipboard',
      copiedCheck: 'Copied ✓',
      toastCopyFail: 'Copy failed — long-press to copy manually',
      toastConnected: 'Connected to Windows',
      toastKicked: 'Disconnected by Windows host',
      toastSkipAll: 'Skipped all {0} already-backed-up files',
      toastSkipSome: 'Skipped {0} duplicates, sending {1} new files',
      toastResumed: 'Resumed from {0}%: {1}',
      toastSavedHash: 'Saved & verified (SHA-256 ✓): {0}',
      toastSaved: 'Saved: {0}',
      toastSendingShot: 'Sending screenshot to PC...',
      toastShotSent: 'Screenshot sent to Windows: {0}',
      toastShotFail: 'Failed to send screenshot',
      toastSkipOn: 'Incremental dedup ON: skipping backed-up files',
      toastSkipOff: 'Incremental dedup OFF',
      toastHashOn: 'End-to-end SHA-256 verification ON',
      toastHashOff: 'Client SHA-256 verification OFF',
      toastBackupReset: 'Incremental backup index reset',
      toastDeleteFail: 'Delete failed',
      toastPasteHint: 'Tap the text box to paste',
      toastEnterText: 'Please enter text to send',
      toastTextSent: 'Sent to Windows',
      toastTextFail: 'Send failed — please retry',
      errUnauth: 'Unauthorized — please verify PIN',
      errInterrupted: 'Transfer interrupted',
      errInitFail: 'Upload init failed ({0})',
      errChunkFail: 'Chunk failed — tap Resume to continue',
      errCompleteFail: 'Failed to finalize file',
      errStall: 'Connection stalled — retrying',
      errServer: 'Server returned {0}',
      errNetLost: 'Network connection lost',
      errAborted: 'Paused or cancelled',
      shotDefaultPrefix: 'iPhone_Shot_',
      timeLocale: 'en-US',
    },
    ja: {
      pageTitle: 'AirBridge · LAN 超高速ファイル転送',
      langShort: '日本語',
      langFull: '日本語',
      themeTip: 'ダーク / ライト切替',
      statusConnecting: 'PC に接続中...',
      statusPaired: 'ペアリング済み · {0}',
      statusDirect: 'LAN 直接接続 · {0}',
      statusFailed: '接続失敗 — 同じ Wi-Fi か確認してください',
      wsConnecting: '接続中',
      wsOnline: '接続済み',
      wsOffline: '切断',
      wsReconnecting: '再接続中',
      sendTitle: 'Windows へ送信',
      heroCapFull: '3並列超高速転送 · 容量無制限 · 空き {0}{1}',
      heroCapFallback: '3並列高速化 · 10GB+ 再開レジューム対応',
      pickMedia: '写真 / 動画',
      pickMediaHint: 'オリジナル画質・複数選択',
      pickFiles: 'ファイル / iCloud',
      pickFilesHint: '書類・圧縮ファイル等',
      pickFolder: 'フォルダごと送信',
      backedCount: '済 {0}',
      resetBackup: 'リセット',
      resetBackupTip: '重複スキップ用のバックアップ履歴を消去',
      verifyHash: 'SHA-256 検証',
      verifyHashTip: '送信後に SHA-256 ハッシュを照合し 100% 破損を防止',
      skipDup: '重複スキップ',
      skipDupTip: 'すでに Windows へバックアップ済みの写真・ファイルを自動スキップ',
      clearDone: '完了を消去',
      receivedHeader: 'PC 受信済み',
      receivedCount: '{0} 件',
      receivedSearchPh: 'PC が受信した履歴ファイルを検索...',
      receivedEmptyTitle: '送信準備完了',
      receivedEmptySub: '上のボタンから写真やファイルを選択（3並列・SHA-256 検証・レジューム対応）',
      receivedNoMatchTitle: '一致するファイルがありません',
      receivedNoMatchSub: '別のキーワードでお試しください',
      savedBadge: '保存済み',
      receiveTitle: 'Windows からのファイル',
      receiveSub: 'PC ウィンドウにドロップしたファイルやフォルダが即座に表示されます',
      viewGrid: 'グリッド',
      viewList: 'リスト',
      btnSelect: '選択',
      btnDone: '完了',
      zipAll: '一括 ZIP',
      selectedCount: '{0} 件選択中',
      selectAll: 'すべて選択',
      deselectAll: '選択解除',
      zipSelected: '選択分を ZIP 保存',
      sharedEmptyTitle: 'PC から共有されたファイルはありません',
      sharedEmptySub: 'PC 側でファイルドロップ・右クリック送信・Ctrl+V スクショ貼り付けを行ってください',
      folderSub: 'フォルダ · {0} 件 · 合計 {1}',
      fileSub: '{0} · {1} 回DL',
      gridFolderMeta: '{0} 件 · ',
      btnView: '開く',
      btnZip: 'ZIP',
      btnZipDownload: 'ZIP 保存',
      btnPreview: 'プレビュー',
      btnPlay: '再生',
      btnDownload: '保存',
      btnDownloadSave: 'ダウンロード',
      libraryTitle: 'Windows ライブラリ',
      librarySub: '許可フォルダを読み取り専用で閲覧 · 動画再生＆書類プレビュー',
      libraryDefaultName: 'ライブラリ',
      zipCurrentDir: 'このフォルダを ZIP',
      librarySearchPh: '現在のフォルダとサブフォルダを検索...',
      libraryEmptyTitle: '許可されたライブラリがありません',
      libraryEmptySub: 'Windows 版 AirBridge の「ライブラリ」から動画・書類・写真フォルダを追加してください',
      libTruncHint: '（上位結果のみ表示）',
      libSearchSummary: '「{0}」の検索結果：{1} 件{2}',
      libBrowseSummary: '全 {0} 件 · ストリーミング再生・原本ダウンロード{1}',
      libDirEmptyTitle: 'このフォルダは空です',
      libDirEmptySub: '上のパスをタップして前の階層へ戻れます',
      libNoMatchTitle: '一致するファイルがありません',
      libNoMatchSub: '別のキーワードでお試しください',
      libReadErrTitle: 'フォルダを読み込めません',
      libReadErrSub: 'Windows 上にフォルダが存在しアクセス可能か確認してください',
      libFolder: 'フォルダ',
      libFolderEnter: 'フォルダ · タップして開く',
      libOpenDir: 'フォルダを開く',
      libEnter: '開く',
      libRootName: 'ルート',
      clipTitle: 'クリップボード＆スクショ',
      clipAutoSync: 'PC 自動同期中',
      textInputPh: 'URL・認証コード・メモ、またはスクショ画像を貼り付けて PC へ送信...',
      btnPasteText: '文字を貼付',
      btnSendShot: 'スクショ/画像送信',
      btnSendToPc: 'PC へ送信',
      liveHistory: 'リアルタイム履歴',
      textCount: '{0} 件',
      textEmptyTitle: 'テキスト履歴はまだありません',
      textEmptySub: 'Windows と iPhone 間でテキストや画像を双方向リアルタイム同期',
      fromWindows: 'Windows から',
      btnCopy: 'コピー',
      btnDelete: '削除',
      shortcutTitle: 'iOS ショートカット（AirDrop 風ワンタップ送信）',
      shortcutSub: '一度設定すれば写真やファイルの「共有メニュー」から直接 PC へ送信できます',
      shortcutFileLabelMdns: 'ファイル送信 URL（固定ドメイン {0} · IP 変更時も有効）',
      shortcutFileLabelIp: 'ファイル送信 URL（PC 側で固定ドメインと固定 PIN を有効にすると便利です）',
      copyFileUrl: 'ファイル送信 URL をコピー',
      shortcutTextLabel: 'テキスト / クリップボード送信 URL',
      copyTextUrl: 'テキスト送信 URL をコピー',
      step1: 'iPhone の <strong>ショートカット</strong> アプリで右上の <strong>+</strong> を押し「Windowsへ送信」を作成します。',
      step2: '下部の <strong>ⓘ</strong> を開き <strong>「共有シートに表示」</strong> をオン（受け取る内容：すべて）にします。',
      step3: '<strong>「URL の内容を取得」</strong> を追加：URL に上記ファイル URL、方法 <strong>POST</strong>、本文 <strong>フォーム</strong>、ファイル項目（キー <code>file</code>、値 <strong>ショートカットの入力</strong>）を設定します。',
      step4: '（任意）<strong>「通知を表示」</strong> を追加すると送信完了時にすぐ通知されます。',
      pwaTitle: 'iPhone のホーム画面に追加',
      pwaDesc: 'Safari 下部の <strong>共有ボタン</strong> → <strong>「ホーム画面に追加」</strong> を選ぶと、ネイティブアプリのように全画面で起動できます。',
      dockSend: '送信',
      dockReceive: '受信',
      dockLibrary: 'ライブラリ',
      dockClip: 'クリップ',
      dockShortcut: '時短',
      pinTitle: '6 桁のセキュリティコードを入力',
      pinSub: 'Windows 版 AirBridge に表示された 6 桁の数字を入力するか、QR コードを読み取ってください。',
      pinConnect: 'Windows に接続',
      pinErrShort: '6 桁の数字コードを入力してください',
      pinErrWrong: 'セキュリティコードが正しくありません',
      pinErrChanged: 'コードが変更または失効しました。再入力してください',
      pinErrNet: 'PC に接続できません。Wi-Fi を確認してください',
      btnClose: '閉じる',
      previewHint: '長押し保存 · ダブルタップ拡大 · スワイプ切替',
      downloadOriginal: '原本をダウンロード',
      wsReconnectTip: 'タップして更新・再接続',
      ptrPull: '下に引いて更新',
      ptrRelease: '離してすぐ更新',
      ptrLoading: '同期中...',
      ptrDone: '同期完了 ✓',
      pauseAll: 'すべて一時停止',
      resumeAll: 'すべて再開',
      retryFailed: '失敗を再試行',
      btnClearText: 'クリア',
      charCountFmt: '{0} 文字',
      dropPortalTitle: 'ドロップして Windows へ高速送信',
      dropPortalSub: '複数ファイルやフォルダ構造ごとそのまま転送',
      shortcutBtnTip: 'iOS ショートカット ＆ ホーム画面追加',
      sendOptionsTitle: '転送オプション',
      optSummaryNone: '標準高速',
      toastRefreshed: '最新の状態に更新しました',
      toastPausedAll: 'すべての転送を一時停止しました',
      toastResumedAll: '転送キューを再開しました',
      toastRetryingFailed: '失敗した {0} 件を再試行中',
      quickCopyTitle: 'Windows クリップボードより',
      quickCopyBtn: '今すぐコピー',
      folderModalTitleFmt: '{0}（{1} 件）',
      folderModalEmpty: 'このフォルダは空です',
      folderModalErr: 'フォルダ内容を読み込めませんでした',
      queueUploadingTitle: '高速転送中 ({0}/{1})',
      queueTitlePaused: '転送キュー ({0}/{1})',
      queueTitleDone: '転送完了 ({0}/{1})',
      queueSubPaused: '{0} 件が停止中 —「再開」で途中から続行できます',
      queueSubDone: '合計 {0} を転送しました',
      queueBadgePending: '再開待ち',
      queueBadgeDone: '完了',
      etaSec: '{0}秒',
      etaMinSec: '{0}分{1}秒',
      etaHrMin: '{0}時間{1}分',
      etaRemain: ' · 残り {0}',
      etaShort: ' · 残 {0}',
      tagWake: ' · スリープ防止',
      tagParallelFiles: ' · {0}並列',
      tagParallelChunks: ' · 3並列分割',
      stResumeWait: 'レジューム待機中',
      stQueued: '待機中',
      stAwaitingConfirm: 'Windows 側の承認を待機中...',
      stReadingChunk: 'パート {0}/{1} 読込中…',
      stRetryingChunk: 'パート {0}/{1} 再接続 ({2}回目)…',
      stFallbackDirect: 'ダイレクト転送へ切替中…',
      stVerifyingHash: '整合性を検証中…',
      stPaused: '一時停止 ({0}%)',
      stSavedPc: 'Windows に保存済み',
      btnCancel: '取消',
      btnPause: '一時停止',
      btnResume: '再開',
      toastThemeDark: 'ダークモードに切り替えました',
      toastThemeLight: 'ライトモードに切り替えました',
      toastLangSwitched: '言語を切り替えました：{0}',
      toastCopied: 'クリップボードにコピーしました',
      copiedCheck: 'コピー済み ✓',
      toastCopyFail: 'コピーできませんでした。長押しして手動でコピーしてください',
      toastConnected: 'Windows に接続しました',
      toastKicked: 'Windows ホストにより切断されました',
      toastSkipAll: '選択した {0} 件はすべてバックアップ済みのためスキップしました',
      toastSkipSome: '{0} 件の重複をスキップし、新規 {1} 件の転送を開始します',
      toastResumed: '{0}% からレジューム再開：{1}',
      toastSavedHash: '保存＆検証完了 (SHA-256 ✓)：{0}',
      toastSaved: '保存完了：{0}',
      toastSendingShot: 'スクリーンショットを PC へ送信中...',
      toastShotSent: 'スクリーンショットを Windows へ送信しました：{0}',
      toastShotFail: '画像の送信に失敗しました',
      toastSkipOn: '重複スキップ ON：バックアップ済みファイルを自動スキップします',
      toastSkipOff: '重複スキップ OFF',
      toastHashOn: 'SHA-256 完全性検証 ON',
      toastHashOff: 'クライアント SHA-256 検証 OFF',
      toastBackupReset: 'バックアップ履歴をリセットしました',
      toastDeleteFail: '削除に失敗しました',
      toastPasteHint: '入力欄をタップして貼り付けてください',
      toastEnterText: '送信するテキストを入力してください',
      toastTextSent: 'Windows へ送信しました',
      toastTextFail: '送信に失敗しました。再試行してください',
      errUnauth: '未認証のため PIN を再入力してください',
      errInterrupted: '転送が中断されました',
      errInitFail: 'アップロード初期化エラー ({0})',
      errChunkFail: 'チャンク送信失敗。「再開」で途中から続行できます',
      errCompleteFail: 'ファイルの結合保存に失敗しました',
      errStall: '通信が停滞したため自動再試行します',
      errServer: 'サーバーエラー ({0})',
      errNetLost: 'ネットワーク接続が切断されました',
      errAborted: '一時停止またはキャンセルされました',
      shotDefaultPrefix: 'iPhoneスクショ_',
      timeLocale: 'ja-JP',
    },
  };

  function normalizeLang(raw) {
    const s = String(raw || '').trim().toLowerCase();
    if (s.startsWith('en')) return 'en';
    if (s.startsWith('ja') || s.startsWith('jp')) return 'ja';
    return 'zh';
  }

  function nextLang(cur) {
    const n = normalizeLang(cur);
    return n === 'zh' ? 'en' : (n === 'en' ? 'ja' : 'zh');
  }

  const savedLangRaw = localStorage.getItem(STORAGE_LANG_KEY);

  const state = {
    token: localStorage.getItem(STORAGE_TOKEN_KEY) || '',
    theme: localStorage.getItem(STORAGE_THEME_KEY) || 'auto',
    lang: savedLangRaw ? normalizeLang(savedLangRaw) : 'zh',
    langManualOverride: !!savedLangRaw,
    wsMode: '',
    wsKey: 'wsConnecting',
    connStatusKey: 'statusConnecting',
    requirePin: true,
    authenticated: false,
    chunkSize: DEFAULT_CHUNK_SIZE,
    freeDiskBytes: -1,
    driveFormat: '',
    mdnsHost: 'airbridge.local',
    preferMdns: true,
    requireConfirm: false,
    enableHttps: false,
    autoSyncClipboard: false,
    serverBackupCount: 0,
    skipDuplicates: localStorage.getItem(STORAGE_SKIP_DUP_KEY) === '1',
    verifySha256: localStorage.getItem(STORAGE_VERIFY_HASH_KEY) !== '0',
    receivedSearchQuery: '',
    localBackupMap: loadLocalBackupMap(),
    serverPort: 9527,
    deviceName: 'Windows',
    sharedItems: [],
    receivedFiles: [],
    textMessages: [],
    libraryRoots: [],
    libActiveRootId: '',
    libCurrentPath: '',
    libSearchQuery: '',
    libViewMode: 'list', // 'list' | 'grid'
    libEntries: [],
    libTruncated: false,
    libSearchTimer: null,
    quickCopyTimer: null,
    quickCopyContent: '',
    uploads: [],
    sharedViewMode: 'list', // 'list' | 'grid'
    selectMode: false,
    selectedIds: new Set(),
    kickedByHost: false,
    isQueueRunning: false,
    wakeLock: null,
    ws: null,
    wsReconnectTimer: null,
    wsPingTimer: null,
    lastSharedSig: '',
    lastReceivedSig: '',
    lastTextSig: '',
    activeTab: 'send',
    previewGallery: [],
    previewIndex: 0,
    previewZoomed: false,
  };

  function t(key, ...args) {
    const dict = I18N[state.lang] || I18N.zh;
    let str = dict[key] ?? I18N.zh[key] ?? key;
    if (args.length > 0) {
      str = str.replace(/\{(\d+)\}/g, (_, i) => (args[Number(i)] !== undefined ? String(args[Number(i)]) : `{${i}}`));
    }
    return str;
  }

  const els = {
    deviceStatusText: document.getElementById('deviceStatusText'),
    heroCapacityText: document.getElementById('heroCapacityText'),
    langToggleBtn: document.getElementById('langToggleBtn'),
    shortcutsGuideBtn: document.getElementById('shortcutsGuideBtn'),
    shortcutModal: document.getElementById('shortcutModal'),
    shortcutModalSheet: document.querySelector('#shortcutModal .modal-sheet'),
    closeShortcutModalBtn: document.getElementById('closeShortcutModalBtn'),
    sendOptionsToggleBtn: document.getElementById('sendOptionsToggleBtn'),
    sendOptionsDrawer: document.getElementById('sendOptionsDrawer'),
    sendOptionsSummaryPill: document.getElementById('sendOptionsSummaryPill'),
    themeToggleBtn: document.getElementById('themeToggleBtn'),
    themeIcon: document.getElementById('themeIcon'),
    wsBadge: document.getElementById('wsBadge'),
    wsDot: document.getElementById('wsDot'),
    wsText: document.getElementById('wsText'),
    ptrIndicator: document.getElementById('ptrIndicator'),
    ptrIcon: document.getElementById('ptrIcon'),
    ptrText: document.getElementById('ptrText'),
    mainContent: document.querySelector('.main-content'),
    brandHeader: document.querySelector('.brand'),
    pickMediaBtn: document.getElementById('pickMediaBtn'),
    pickFilesBtn: document.getElementById('pickFilesBtn'),
    pickFolderBtn: document.getElementById('pickFolderBtn'),
    mediaInput: document.getElementById('mediaInput'),
    fileInput: document.getElementById('fileInput'),
    folderInput: document.getElementById('folderInput'),
    skipDupToggle: document.getElementById('skipDupToggle'),
    verifyHashToggle: document.getElementById('verifyHashToggle'),
    receivedSearchInput: document.getElementById('receivedSearchInput'),
    receivedSearchClearBtn: document.getElementById('receivedSearchClearBtn'),
    backupCountPill: document.getElementById('backupCountPill'),
    resetBackupBtn: document.getElementById('resetBackupBtn'),
    dropZone: document.getElementById('dropZone'),
    globalDropOverlay: document.getElementById('globalDropOverlay'),
    dockTabbar: document.getElementById('dockTabbar'),
    sendBadge: document.getElementById('sendBadge'),
    uploadQueueSection: document.getElementById('uploadQueueSection'),
    queueSummaryTitle: document.getElementById('queueSummaryTitle'),
    queueSummarySub: document.getElementById('queueSummarySub'),
    queueBatchBar: document.getElementById('queueBatchBar'),
    pauseAllUploadsBtn: document.getElementById('pauseAllUploadsBtn'),
    resumeAllUploadsBtn: document.getElementById('resumeAllUploadsBtn'),
    retryFailedUploadsBtn: document.getElementById('retryFailedUploadsBtn'),
    clearDoneUploadsBtn: document.getElementById('clearDoneUploadsBtn'),
    uploadQueueList: document.getElementById('uploadQueueList'),
    overallSpeedBadge: document.getElementById('overallSpeedBadge'),
    receivedList: document.getElementById('receivedList'),
    receivedCountText: document.getElementById('receivedCountText'),
    sharedList: document.getElementById('sharedList'),
    sharedBadge: document.getElementById('sharedBadge'),
    gridViewBtn: document.getElementById('gridViewBtn'),
    selectModeBtn: document.getElementById('selectModeBtn'),
    multiSelectBar: document.getElementById('multiSelectBar'),
    selectedCountLabel: document.getElementById('selectedCountLabel'),
    selectAllBtn: document.getElementById('selectAllBtn'),
    downloadSelectedBtn: document.getElementById('downloadSelectedBtn'),
    downloadAllBtn: document.getElementById('downloadAllBtn'),
    libraryBadge: document.getElementById('libraryBadge'),
    libSubtitle: document.getElementById('libSubtitle'),
    libViewBtn: document.getElementById('libViewBtn'),
    libZipCurBtn: document.getElementById('libZipCurBtn'),
    libraryRootPills: document.getElementById('libraryRootPills'),
    libraryControls: document.getElementById('libraryControls'),
    libraryBreadcrumbs: document.getElementById('libraryBreadcrumbs'),
    librarySearchInput: document.getElementById('librarySearchInput'),
    librarySearchClearBtn: document.getElementById('librarySearchClearBtn'),
    libraryEntryList: document.getElementById('libraryEntryList'),
    clipboardAutoBadge: document.getElementById('clipboardAutoBadge'),
    quickCopyBanner: document.getElementById('quickCopyBanner'),
    quickCopyPreview: document.getElementById('quickCopyPreview'),
    quickCopyActionBtn: document.getElementById('quickCopyActionBtn'),
    quickCopyDismissBtn: document.getElementById('quickCopyDismissBtn'),
    textInput: document.getElementById('textInput'),
    textMetaRow: document.getElementById('textMetaRow'),
    textCharCount: document.getElementById('textCharCount'),
    clearTextInputBtn: document.getElementById('clearTextInputBtn'),
    pasteBtn: document.getElementById('pasteBtn'),
    sendClipImgBtn: document.getElementById('sendClipImgBtn'),
    clipImageInput: document.getElementById('clipImageInput'),
    sendTextBtn: document.getElementById('sendTextBtn'),
    textList: document.getElementById('textList'),
    textCountText: document.getElementById('textCountText'),
    shortcutFileLabel: document.getElementById('shortcutFileLabel'),
    shortcutFileUrl: document.getElementById('shortcutFileUrl'),
    shortcutTextUrl: document.getElementById('shortcutTextUrl'),
    pinModal: document.getElementById('pinModal'),
    pinInput: document.getElementById('pinInput'),
    pinError: document.getElementById('pinError'),
    pinSubmitBtn: document.getElementById('pinSubmitBtn'),
    folderModal: document.getElementById('folderModal'),
    folderModalSheet: document.querySelector('#folderModal .modal-sheet'),
    folderModalTitle: document.getElementById('folderModalTitle'),
    folderModalList: document.getElementById('folderModalList'),
    closeFolderModalBtn: document.getElementById('closeFolderModalBtn'),
    previewModal: document.getElementById('previewModal'),
    previewTitle: document.getElementById('previewTitle'),
    previewCounter: document.getElementById('previewCounter'),
    previewPrevBtn: document.getElementById('previewPrevBtn'),
    previewNextBtn: document.getElementById('previewNextBtn'),
    previewBody: document.getElementById('previewBody'),
    previewDownloadLink: document.getElementById('previewDownloadLink'),
    closePreviewModalBtn: document.getElementById('closePreviewModalBtn'),
    toast: document.getElementById('toast'),
  };

  function loadLocalBackupMap() {
    try {
      const raw = localStorage.getItem(STORAGE_BACKUP_KEYS);
      if (!raw) return {};
      const parsed = JSON.parse(raw);
      return parsed && typeof parsed === 'object' ? parsed : {};
    } catch {
      return {};
    }
  }

  function saveLocalBackupMap() {
    try {
      const entries = Object.entries(state.localBackupMap);
      if (entries.length > MAX_LOCAL_BACKUP_KEYS) {
        entries.sort((a, b) => a[1] - b[1]);
        const trimmed = Object.fromEntries(entries.slice(entries.length - MAX_LOCAL_BACKUP_KEYS));
        state.localBackupMap = trimmed;
      }
      localStorage.setItem(STORAGE_BACKUP_KEYS, JSON.stringify(state.localBackupMap));
    } catch {}
  }

  function recordLocalBackupKey(key) {
    if (!key) return;
    state.localBackupMap[key] = Date.now();
    saveLocalBackupMap();
    updateBackupBadgeUi();
  }

  function updateBackupBadgeUi() {
    if (els.skipDupToggle) els.skipDupToggle.checked = state.skipDuplicates;
    if (els.verifyHashToggle) els.verifyHashToggle.checked = state.verifySha256;
    if (els.backupCountPill) {
      const localCount = Object.keys(state.localBackupMap).length;
      const shown = Math.max(localCount, state.serverBackupCount || 0);
      els.backupCountPill.textContent = t('backedCount', shown);
    }
    if (els.sendOptionsSummaryPill) {
      const tags = [];
      if (state.verifySha256) tags.push('SHA-256 ✓');
      if (state.skipDuplicates) tags.push(t('skipDup'));
      els.sendOptionsSummaryPill.textContent = tags.length ? tags.join(' · ') : t('optSummaryNone');
    }
  }

  function refreshConnectionStatusText() {
    if (!els.deviceStatusText) return;
    if (state.connStatusKey === 'statusPaired' || state.connStatusKey === 'statusDirect') {
      els.deviceStatusText.textContent = t(state.connStatusKey, state.deviceName);
    } else {
      els.deviceStatusText.textContent = t(state.connStatusKey);
    }
  }

  function applyWebLanguage(lang, persist = false) {
    const normalized = normalizeLang(lang);
    state.lang = normalized;
    if (persist) {
      state.langManualOverride = true;
      localStorage.setItem(STORAGE_LANG_KEY, normalized);
    }
    document.documentElement.lang = normalized === 'en' ? 'en' : (normalized === 'ja' ? 'ja' : 'zh-CN');
    document.title = t('pageTitle');
    if (els.langToggleBtn) {
      els.langToggleBtn.textContent = t('langShort');
    }

    document.querySelectorAll('[data-i18n]').forEach((el) => {
      el.textContent = t(el.dataset.i18n);
    });
    document.querySelectorAll('[data-i18n-html]').forEach((el) => {
      el.innerHTML = t(el.dataset.i18nHtml);
    });
    document.querySelectorAll('[data-i18n-placeholder]').forEach((el) => {
      el.placeholder = t(el.dataset.i18nPlaceholder);
    });
    document.querySelectorAll('[data-i18n-title]').forEach((el) => {
      el.title = t(el.dataset.i18nTitle);
    });

    state.lastSharedSig = '';
    state.lastReceivedSig = '';
    state.lastTextSig = '';

    refreshConnectionStatusText();
    setWsStatus(state.wsMode, state.wsKey);
    updateHeroCapacityText();
    updateBackupBadgeUi();
    updateShortcutUrls();
    renderUploadQueue();
    renderReceivedFiles();
    renderSharedItems();
    renderTextMessages();
    if (state.libraryRoots.length > 0) {
      const curRoot = state.libraryRoots.find((r) => r.id === state.libActiveRootId);
      renderLibraryView(curRoot?.name || t('libraryDefaultName'));
    } else {
      updateLibraryRootsUi(false);
    }
  }

  // Pure-JS SHA-256 fallback (for non-HTTPS LAN where Web Crypto crypto.subtle is unavailable)
  const SHA256_K = new Uint32Array([
    0x428a2f98,0x71374491,0xb5c0fbcf,0xe9b5dba5,0x3956c25b,0x59f111f1,0x923f82a4,0xab1c5ed5,
    0xd807aa98,0x12835b01,0x243185be,0x550c7dc3,0x72be5d74,0x80deb1fe,0x9bdc06a7,0xc19bf174,
    0xe49b69c1,0xefbe4786,0x0fc19dc6,0x240ca1cc,0x2de92c6f,0x4a7484aa,0x5cb0a9dc,0x76f988da,
    0x983e5152,0xa831c66d,0xb00327c8,0xbf597fc7,0xc6e00bf3,0xd5a79147,0x06ca6351,0x14292967,
    0x27b70a85,0x2e1b2138,0x4d2c6dfc,0x53380d13,0x650a7354,0x766a0abb,0x81c2c92e,0x92722c85,
    0xa2bfe8a1,0xa81a664b,0xc24b8b70,0xc76c51a3,0xd192e819,0xd6990624,0xf40e3585,0x106aa070,
    0x19a4c116,0x1e376c08,0x2748774c,0x34b0bcb5,0x391c0cb3,0x4ed8aa4a,0x5b9cca4f,0x682e6ff3,
    0x748f82ee,0x78a5636f,0x84c87814,0x8cc70208,0x90befffa,0xa4506ceb,0xbef9a3f7,0xc67178f2,
  ]);

  function createJsSha256() {
    let h0=0x6a09e667,h1=0xbb67ae85,h2=0x3c6ef372,h3=0xa54ff53a,h4=0x510e527f,h5=0x9b05688c,h6=0x1f83d9ab,h7=0x5be0cd19;
    const block = new Uint8Array(64);
    const w = new Uint32Array(64);
    let blockLen = 0, totalBytes = 0;

    const compress = (buf, off) => {
      for (let i = 0; i < 16; i++) {
        w[i] = ((buf[off + i*4] << 24) | (buf[off + i*4 + 1] << 16) | (buf[off + i*4 + 2] << 8) | buf[off + i*4 + 3]) >>> 0;
      }
      for (let i = 16; i < 64; i++) {
        const s0 = ((w[i-15] >>> 7) | (w[i-15] << 25)) ^ ((w[i-15] >>> 18) | (w[i-15] << 14)) ^ (w[i-15] >>> 3);
        const s1 = ((w[i-2] >>> 17) | (w[i-2] << 15)) ^ ((w[i-2] >>> 19) | (w[i-2] << 13)) ^ (w[i-2] >>> 10);
        w[i] = (w[i-16] + s0 + w[i-7] + s1) >>> 0;
      }
      let a=h0,b=h1,c=h2,d=h3,e=h4,f=h5,g=h6,h=h7;
      for (let i = 0; i < 64; i++) {
        const S1 = ((e >>> 6) | (e << 26)) ^ ((e >>> 11) | (e << 21)) ^ ((e >>> 25) | (e << 7));
        const ch = (e & f) ^ ((~e) & g);
        const t1 = (h + S1 + ch + SHA256_K[i] + w[i]) >>> 0;
        const S0 = ((a >>> 2) | (a << 30)) ^ ((a >>> 13) | (a << 19)) ^ ((a >>> 22) | (a << 10));
        const maj = (a & b) ^ (a & c) ^ (b & c);
        const t2 = (S0 + maj) >>> 0;
        h=g; g=f; f=e; e=(d + t1) >>> 0; d=c; c=b; b=a; a=(t1 + t2) >>> 0;
      }
      h0=(h0+a)>>>0; h1=(h1+b)>>>0; h2=(h2+c)>>>0; h3=(h3+d)>>>0;
      h4=(h4+e)>>>0; h5=(h5+f)>>>0; h6=(h6+g)>>>0; h7=(h7+h)>>>0;
    };

    return {
      update(bytes) {
        totalBytes += bytes.length;
        let pos = 0;
        if (blockLen > 0) {
          const take = Math.min(64 - blockLen, bytes.length);
          block.set(bytes.subarray(0, take), blockLen);
          blockLen += take; pos += take;
          if (blockLen === 64) { compress(block, 0); blockLen = 0; }
        }
        while (pos + 64 <= bytes.length) { compress(bytes, pos); pos += 64; }
        if (pos < bytes.length) {
          block.set(bytes.subarray(pos), 0);
          blockLen = bytes.length - pos;
        }
      },
      hex() {
        block[blockLen++] = 0x80;
        if (blockLen > 56) {
          block.fill(0, blockLen, 64); compress(block, 0); blockLen = 0;
        }
        block.fill(0, blockLen, 56);
        const bitHi = Math.floor(totalBytes / 0x20000000);
        const bitLo = (totalBytes * 8) >>> 0;
        const dv = new DataView(block.buffer);
        dv.setUint32(56, bitHi, false);
        dv.setUint32(60, bitLo, false);
        compress(block, 0);
        return [h0,h1,h2,h3,h4,h5,h6,h7].map((v) => v.toString(16).padStart(8, '0')).join('');
      },
    };
  }

  function readBlobViaFileReader(blob, timeoutMs) {
    return new Promise((resolve, reject) => {
      const reader = new FileReader();
      let settled = false;
      const timer = setTimeout(() => {
        if (settled) return;
        settled = true;
        try { reader.abort(); } catch {}
        const e = new Error('SLICE_READ_TIMEOUT');
        e.isSliceReadError = true;
        reject(e);
      }, timeoutMs);

      reader.onload = () => {
        if (settled) return;
        settled = true;
        clearTimeout(timer);
        resolve(reader.result);
      };
      reader.onerror = () => {
        if (settled) return;
        settled = true;
        clearTimeout(timer);
        const e = new Error('SLICE_READ_ERROR');
        e.isSliceReadError = true;
        reject(e);
      };
      reader.onabort = () => {
        if (settled) return;
        settled = true;
        clearTimeout(timer);
        const e = new Error('SLICE_READ_ABORTED');
        e.isSliceReadError = true;
        reject(e);
      };
      try {
        reader.readAsArrayBuffer(blob);
      } catch (err) {
        if (!settled) {
          settled = true;
          clearTimeout(timer);
          const e = new Error(err?.message || 'SLICE_READ_ERROR');
          e.isSliceReadError = true;
          reject(e);
        }
      }
    });
  }

  async function readBlobAsArrayBuffer(blob, expectedLen = -1, timeoutMs = CHUNK_READ_TIMEOUT_MS) {
    const validateBuf = (buf) => {
      if (!(buf instanceof ArrayBuffer)) {
        const e = new Error('SLICE_INVALID_BUFFER');
        e.isSliceReadError = true;
        throw e;
      }
      if (expectedLen > 0 && buf.byteLength !== expectedLen) {
        const e = new Error(`SLICE_LEN_MISMATCH_${buf.byteLength}_${expectedLen}`);
        e.isSliceReadError = true;
        throw e;
      }
      return buf;
    };

    if (typeof blob.arrayBuffer === 'function') {
      let timerId = null;
      try {
        const buf = await Promise.race([
          blob.arrayBuffer(),
          new Promise((_, reject) => {
            timerId = setTimeout(() => {
              const e = new Error('SLICE_READ_TIMEOUT');
              e.isSliceReadError = true;
              reject(e);
            }, timeoutMs);
          }),
        ]);
        return validateBuf(buf);
      } catch {
        // Fallback to FileReader below (recovers on WebKit versions where blob.arrayBuffer() stalls)
      } finally {
        clearTimeout(timerId);
      }
    }

    const frBuf = await readBlobViaFileReader(blob, timeoutMs);
    return validateBuf(frBuf);
  }

  async function computeFileSha256Hex(file) {
    if (!file) return null;
    // Cap whole-file ArrayBuffer allocation so iOS Safari never hits WebKit OOM JetSam on large videos!
    // (Windows server automatically computes SHA-256 asynchronously on disk for larger videos.)
    const subtleLimit = IS_IOS ? 16 * 1024 * 1024 : 24 * 1024 * 1024;
    if (window.crypto?.subtle && file.size <= subtleLimit) {
      const buf = await readBlobAsArrayBuffer(file, file.size, 10000);
      const digest = await window.crypto.subtle.digest('SHA-256', buf);
      return Array.from(new Uint8Array(digest)).map((b) => b.toString(16).padStart(2, '0')).join('');
    }
    // Pure-JS incremental fallback in plain HTTP LAN mode (capped at 8 MB on iOS so videos finalize instantly)
    const jsLimit = IS_IOS ? 8 * 1024 * 1024 : 16 * 1024 * 1024;
    if (file.size <= jsLimit) {
      const hasher = createJsSha256();
      const sliceSize = 1024 * 1024;
      for (let off = 0; off < file.size; off += sliceSize) {
        const end = Math.min(file.size, off + sliceSize);
        const chunkBuf = await readBlobAsArrayBuffer(file.slice(off, end), end - off, 8000);
        hasher.update(new Uint8Array(chunkBuf));
        await new Promise((r) => setTimeout(r, 0));
      }
      return hasher.hex();
    }
    return null;
  }

  function showQuickCopyBanner(text) {
    if (!els.quickCopyBanner || !text) return;
    state.quickCopyContent = text;
    els.quickCopyPreview.textContent = text.replace(/\s+/g, ' ').slice(0, 120);
    els.quickCopyBanner.classList.remove('hidden');
    clearTimeout(state.quickCopyTimer);
    state.quickCopyTimer = setTimeout(() => {
      els.quickCopyBanner.classList.add('hidden');
    }, 9500);
  }

  // ---------- Theme Handling ----------

  function isCurrentlyDark() {
    if (state.theme === 'dark') return true;
    if (state.theme === 'light') return false;
    return window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches;
  }

  function applyTheme() {
    if (state.theme === 'dark' || state.theme === 'light') {
      document.documentElement.setAttribute('data-theme', state.theme);
    } else {
      document.documentElement.removeAttribute('data-theme');
    }
    const dark = isCurrentlyDark();
    els.themeIcon.innerHTML = dark
      ? '<circle cx="12" cy="12" r="4"></circle><path d="M12 2v2m0 16v2M4.93 4.93l1.41 1.41m11.32 11.32 1.41 1.41M2 12h2m16 0h2M4.93 19.07l1.41-1.41m11.32-11.32 1.41-1.41"></path>'
      : '<path d="M21 12.79A9 9 0 1 1 11.21 3 7 7 0 0 0 21 12.79z"></path>';
  }

  els.themeToggleBtn.addEventListener('click', () => {
    state.theme = isCurrentlyDark() ? 'light' : 'dark';
    localStorage.setItem(STORAGE_THEME_KEY, state.theme);
    applyTheme();
    showToast(state.theme === 'dark' ? t('toastThemeDark') : t('toastThemeLight'));
  });

  els.langToggleBtn?.addEventListener('click', () => {
    const next = nextLang(state.lang);
    applyWebLanguage(next, true);
    showToast(t('toastLangSwitched', t('langFull')));
  });

  applyTheme();

  // ---------- Screen Wake Lock ----------

  async function acquireWakeLock() {
    if (!('wakeLock' in navigator) || state.wakeLock) return;
    try {
      state.wakeLock = await navigator.wakeLock.request('screen');
      state.wakeLock.addEventListener('release', () => { state.wakeLock = null; });
    } catch {}
  }

  async function releaseWakeLock() {
    if (!state.wakeLock) return;
    try { await state.wakeLock.release(); } catch {}
    state.wakeLock = null;
  }

  // ---------- Helpers ----------

  function hapticTap(ms = 8) {
    try {
      if (navigator.vibrate) navigator.vibrate(ms);
    } catch {}
  }

  let toastTimer = null;
  function showToast(msg, tone = 'info') {
    els.toast.textContent = msg;
    els.toast.classList.remove('hidden', 'toast-success', 'toast-error');
    if (tone === 'success') els.toast.classList.add('toast-success');
    else if (tone === 'error') els.toast.classList.add('toast-error');
    // Restart spring animation cleanly when consecutive toasts appear
    els.toast.style.animation = 'none';
    void els.toast.offsetWidth;
    els.toast.style.animation = '';
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => els.toast.classList.add('hidden'), 2600);
  }

  function formatBytes(bytes) {
    if (!Number.isFinite(bytes) || bytes <= 0) return '0 B';
    const units = ['B', 'KB', 'MB', 'GB', 'TB'];
    let v = bytes;
    let i = 0;
    while (v >= 1024 && i < units.length - 1) {
      v /= 1024;
      i++;
    }
    return i === 0 ? `${Math.round(v)} B` : `${v.toFixed(v >= 100 ? 0 : v >= 10 ? 1 : 2)} ${units[i]}`;
  }

  function formatSpeed(bps) {
    if (!Number.isFinite(bps) || bps <= 0) return '0 MB/s';
    return `${formatBytes(bps)}/s`;
  }

  function formatEta(seconds) {
    if (!Number.isFinite(seconds) || seconds <= 0) return '';
    if (seconds < 60) return t('etaSec', Math.ceil(seconds));
    const mins = Math.floor(seconds / 60);
    const secs = Math.ceil(seconds % 60);
    if (mins < 60) return t('etaMinSec', mins, secs);
    const hrs = Math.floor(mins / 60);
    return t('etaHrMin', hrs, mins % 60);
  }

  function formatTime(unixMs) {
    if (!unixMs) return '';
    return new Date(unixMs).toLocaleTimeString(t('timeLocale'), { hour: '2-digit', minute: '2-digit', second: '2-digit' });
  }

  function escapeHtml(str) {
    return String(str ?? '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;');
  }

  function linkify(text) {
    return escapeHtml(text).replace(/(https?:\/\/[^\s<]+)/gi, '<a href="$1" target="_blank" rel="noopener">$1</a>');
  }

  function buildFileKey(file, relativePath = '') {
    const idPart = relativePath || file.webkitRelativePath || file.name || 'file';
    return `${idPart}|${file.size || 0}|${file.lastModified || 0}`;
  }

  function extractSubdir(relativePath) {
    if (!relativePath) return '';
    const norm = relativePath.replace(/\\/g, '/').replace(/^\/+/, '');
    const idx = norm.lastIndexOf('/');
    return idx > 0 ? norm.slice(0, idx) : '';
  }

  function isBrowserThumbImage(name) {
    const ext = (name.split('.').pop() || '').toLowerCase();
    return ['jpg', 'jpeg', 'png', 'gif', 'webp', 'bmp', 'svg'].includes(ext);
  }

  function fileChipHtml(name, isDir, thumbUrl = '') {
    if (thumbUrl) {
      return `<div class="file-chip"><img class="thumb-img" loading="lazy" src="${thumbUrl}" alt="" /></div>`;
    }
    if (isDir) return '<div class="file-chip chip-dir">DIR</div>';
    const rawExt = (name.split('.').pop() || '').toUpperCase();
    const ext = rawExt && rawExt !== name.toUpperCase() ? rawExt.slice(0, 4) : 'FILE';
    let cls = 'chip-doc';
    if (['JPG', 'JPEG', 'PNG', 'GIF', 'WEBP', 'HEIC', 'HEIF', 'BMP', 'DNG'].includes(ext)) cls = 'chip-img';
    else if (['MP4', 'MOV', 'M4V', 'MKV', 'WEBM', 'AVI'].includes(ext)) cls = 'chip-vid';
    else if (['MP3', 'M4A', 'WAV', 'FLAC', 'AAC', 'OGG'].includes(ext)) cls = 'chip-aud';
    else if (ext === 'PDF') cls = 'chip-pdf';
    else if (['ZIP', 'RAR', '7Z', 'TAR', 'GZ'].includes(ext)) cls = 'chip-zip';
    const label = ext === 'JPEG' ? 'JPG' : ext;
    return `<div class="file-chip ${cls}">${escapeHtml(label)}</div>`;
  }

  function authHeaders(extra = {}) {
    const headers = { ...extra };
    if (state.token) headers['X-AirBridge-Token'] = state.token;
    return headers;
  }

  function withTokenUrl(path) {
    if (!state.token) return path;
    const sep = path.includes('?') ? '&' : '?';
    return `${path}${sep}token=${encodeURIComponent(state.token)}`;
  }

  function updateHeroCapacityText() {
    if (!els.heroCapacityText) return;
    if (state.freeDiskBytes > 0) {
      const fmt = state.driveFormat ? ` (${state.driveFormat})` : '';
      els.heroCapacityText.textContent = t('heroCapFull', formatBytes(state.freeDiskBytes), fmt);
    } else {
      els.heroCapacityText.textContent = t('heroCapFallback');
    }
  }

  async function apiFetch(url, options = {}) {
    const res = await fetch(url, {
      ...options,
      credentials: 'same-origin',
      headers: authHeaders(options.headers || {}),
    });
    if (res.status === 401) {
      state.authenticated = false;
      showPinModal(t('pinErrChanged'));
      throw new Error('UNAUTHORIZED');
    }
    return res;
  }

  async function copyToClipboard(text, btnEl = null) {
    let ok = false;
    if (navigator.clipboard && window.isSecureContext) {
      try {
        await navigator.clipboard.writeText(text);
        ok = true;
      } catch {}
    }
    if (!ok) {
      const ta = document.createElement('textarea');
      ta.value = text;
      ta.setAttribute('readonly', '');
      ta.style.position = 'fixed';
      ta.style.opacity = '0';
      document.body.appendChild(ta);
      ta.focus();
      ta.select();
      try { ok = document.execCommand('copy'); } catch { ok = false; }
      document.body.removeChild(ta);
    }

    if (ok) {
      hapticTap(10);
      showToast(t('toastCopied'), 'success');
      if (btnEl) {
        const prev = btnEl.textContent;
        btnEl.textContent = t('copiedCheck');
        btnEl.classList.add('copied');
        setTimeout(() => {
          btnEl.textContent = btnEl.dataset.i18n ? t(btnEl.dataset.i18n) : prev;
          btnEl.classList.remove('copied');
        }, 1500);
      }
    } else {
      showToast(t('toastCopyFail'), 'error');
    }
  }

  function updateShortcutUrls() {
    const port = state.serverPort || window.location.port || '9527';
    const baseOrigin = (state.preferMdns && state.mdnsHost)
      ? `${window.location.protocol}//${state.mdnsHost}:${port}`
      : window.location.origin;
    const tokenPart = state.requirePin && state.token ? `?token=${encodeURIComponent(state.token)}` : '';
    if (els.shortcutFileLabel) {
      els.shortcutFileLabel.textContent = (state.preferMdns && state.mdnsHost)
        ? t('shortcutFileLabelMdns', state.mdnsHost)
        : t('shortcutFileLabelIp');
    }
    els.shortcutFileUrl.textContent = `${baseOrigin}/api/shortcut/upload${tokenPart}`;
    els.shortcutTextUrl.textContent = `${baseOrigin}/api/shortcut/text${tokenPart}`;
  }

  function showPinModal(errorMsg = '') {
    els.pinModal.classList.remove('hidden');
    if (errorMsg) {
      els.pinError.textContent = errorMsg;
      els.pinError.classList.remove('hidden');
    } else {
      els.pinError.classList.add('hidden');
    }
    setTimeout(() => els.pinInput.focus(), 80);
  }

  function hidePinModal() {
    els.pinModal.classList.add('hidden');
    els.pinError.classList.add('hidden');
  }

  function triggerPinShake() {
    const card = els.pinModal?.querySelector('.modal-card');
    if (!card) return;
    card.classList.remove('shake');
    void card.offsetWidth;
    card.classList.add('shake');
    hapticTap(24);
  }

  async function submitPin() {
    const pin = els.pinInput.value.trim();
    if (pin.length < 4) {
      showPinModal(t('pinErrShort'));
      triggerPinShake();
      return;
    }
    els.pinSubmitBtn.disabled = true;
    try {
      const res = await fetch('/api/auth/verify', {
        method: 'POST',
        credentials: 'same-origin',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ pin }),
      });
      const data = await res.json();
      if (!res.ok || !data.ok) {
        showPinModal(data.error || t('pinErrWrong'));
        triggerPinShake();
        els.pinInput.value = '';
        return;
      }
      state.token = data.token || pin;
      localStorage.setItem(STORAGE_TOKEN_KEY, state.token);
      state.authenticated = true;
      hidePinModal();
      updateShortcutUrls();
      await refreshState();
      connectWebSocket();
      showToast(t('toastConnected'), 'success');
    } catch {
      showPinModal(t('pinErrNet'));
      triggerPinShake();
    } finally {
      els.pinSubmitBtn.disabled = false;
    }
  }

  async function bootstrap() {
    applyWebLanguage(state.lang, false);
    const params = new URLSearchParams(window.location.search);
    const urlToken = params.get('t') || params.get('token');
    if (urlToken) {
      state.token = urlToken.trim();
      localStorage.setItem(STORAGE_TOKEN_KEY, state.token);
      window.history.replaceState({}, '', window.location.pathname + window.location.hash);
    }

    try {
      const res = await fetch('/api/auth/status', {
        credentials: 'same-origin',
        headers: authHeaders(),
      });
      const info = await res.json();
      state.requirePin = !!info.requirePin;
      state.authenticated = !!info.authenticated;
      state.deviceName = info.deviceName || 'Windows';
      if (info.chunkSize) state.chunkSize = info.chunkSize;
      if (typeof info.freeDiskBytes === 'number') state.freeDiskBytes = info.freeDiskBytes;
      state.driveFormat = info.driveFormat || '';
      if (info.mdnsHost) state.mdnsHost = info.mdnsHost;
      if (typeof info.preferMdns === 'boolean') state.preferMdns = info.preferMdns;
      if (typeof info.requireConfirm === 'boolean') state.requireConfirm = info.requireConfirm;
      if (typeof info.enableHttps === 'boolean') state.enableHttps = info.enableHttps;
      if (info.port) state.serverPort = info.port;
      if (!state.langManualOverride && info.language && normalizeLang(info.language) !== state.lang) {
        applyWebLanguage(info.language, false);
      }

      state.connStatusKey = 'statusPaired';
      refreshConnectionStatusText();
      updateHeroCapacityText();
      updateShortcutUrls();

      if (!state.authenticated && state.requirePin) {
        showPinModal();
      } else {
        hidePinModal();
        await refreshState();
        connectWebSocket();
      }
    } catch {
      state.connStatusKey = 'statusFailed';
      refreshConnectionStatusText();
      setWsStatus('offline', 'wsOffline');
    }
  }

  function setWsStatus(mode, key) {
    state.wsMode = mode;
    state.wsKey = key;
    els.wsDot.className = `dot ${mode}`;
    els.wsText.textContent = t(key);
  }

  function connectWebSocket() {
    clearTimeout(state.wsReconnectTimer);
    clearInterval(state.wsPingTimer);
    if (state.ws && (state.ws.readyState === WebSocket.OPEN || state.ws.readyState === WebSocket.CONNECTING)) {
      return;
    }

    const proto = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
    const wsUrl = withTokenUrl(`${proto}//${window.location.host}/ws`);
    setWsStatus('', 'wsConnecting');

    const ws = new WebSocket(wsUrl);
    state.ws = ws;

    ws.onopen = () => {
      setWsStatus('online', 'wsOnline');
      state.wsPingTimer = setInterval(() => {
        if (ws.readyState === WebSocket.OPEN) ws.send('{"type":"ping"}');
      }, 20000);
    };

    ws.onmessage = (ev) => {
      try {
        const msg = JSON.parse(ev.data);
        if (msg.type === 'pong') return;
        if (msg.type === 'kicked') {
          state.kickedByHost = true;
          setWsStatus('offline', 'wsOffline');
          showToast(t('toastKicked'));
          ws.close();
          return;
        }
        if (msg.type === 'text_added' && msg.data?.message) {
          if (msg.data.message.sender === 'Windows') {
            showQuickCopyBanner(msg.data.message.content || '');
          }
          refreshState();
        } else if (msg.type === 'received_updated') {
          // While uploading large videos, don't flood Safari's 6-connection host pool with /api/state polls
          if (!state.isQueueRunning) {
            refreshState();
          }
        } else if (['shared_updated', 'text_updated', 'clients_updated', 'library_updated', 'settings_updated'].includes(msg.type)) {
          refreshState();
        }
      } catch {}
    };

    ws.onclose = () => {
      clearInterval(state.wsPingTimer);
      setWsStatus('offline', state.kickedByHost ? 'wsOffline' : 'wsReconnecting');
      state.ws = null;
      if (state.authenticated && !state.kickedByHost) {
        state.wsReconnectTimer = setTimeout(connectWebSocket, 2200);
      }
    };

    ws.onerror = () => ws.close();
  }

  async function refreshState() {
    if (!state.authenticated && state.requirePin) return;
    try {
      const res = await apiFetch('/api/state');
      const data = await res.json();
      state.deviceName = data.deviceName || state.deviceName;
      if (typeof data.freeDiskBytes === 'number') state.freeDiskBytes = data.freeDiskBytes;
      state.driveFormat = data.driveFormat || state.driveFormat;
      if (data.mdnsHost) state.mdnsHost = data.mdnsHost;
      if (typeof data.preferMdns === 'boolean') state.preferMdns = data.preferMdns;
      if (typeof data.requireConfirm === 'boolean') state.requireConfirm = data.requireConfirm;
      if (typeof data.enableHttps === 'boolean') state.enableHttps = data.enableHttps;
      if (typeof data.autoSyncClipboard === 'boolean') state.autoSyncClipboard = data.autoSyncClipboard;
      if (typeof data.backupIndexCount === 'number') state.serverBackupCount = data.backupIndexCount;
      if (data.port) state.serverPort = data.port;

      state.sharedItems = data.sharedItems || [];
      state.receivedFiles = data.receivedFiles || [];
      state.textMessages = data.textMessages || [];
      const prevRootSig = JSON.stringify(state.libraryRoots.map((r) => [r.id, r.name, r.exists]));
      state.libraryRoots = data.libraryRoots || [];
      const nextRootSig = JSON.stringify(state.libraryRoots.map((r) => [r.id, r.name, r.exists]));

      state.connStatusKey = 'statusDirect';
      if (!state.langManualOverride && data.language && normalizeLang(data.language) !== state.lang) {
        applyWebLanguage(data.language, false);
      }
      refreshConnectionStatusText();
      if (els.clipboardAutoBadge) {
        els.clipboardAutoBadge.classList.toggle('hidden', !state.autoSyncClipboard);
      }
      updateBackupBadgeUi();
      updateHeroCapacityText();
      updateShortcutUrls();
      renderSharedItems();
      renderReceivedFiles();
      renderTextMessages();
      updateLibraryRootsUi(prevRootSig !== nextRootSig);
    } catch {}
  }

  // ---------- 3-Way Parallel Resumable Upload Engine (with Incremental Dedup & Folder Structure) ----------

  async function enqueueFiles(fileList, explicitPairs = null) {
    const pairs = explicitPairs
      ? explicitPairs
      : Array.from(fileList || []).map((file) => ({
          file,
          relativePath: file.webkitRelativePath || '',
        }));
    if (pairs.length === 0) return;

    let candidates = pairs.map(({ file, relativePath }) => ({
      file,
      relativePath: relativePath || '',
      fileKey: buildFileKey(file, relativePath),
    }));

    let skippedCount = 0;
    if (state.skipDuplicates) {
      const serverExisting = new Set();
      try {
        const res = await apiFetch('/api/backup/check', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ keys: candidates.map((c) => c.fileKey) }),
        });
        if (res.ok) {
          const data = await res.json();
          if (Array.isArray(data.existingKeys)) {
            for (const k of data.existingKeys) serverExisting.add(k);
          }
          if (typeof data.totalBackedUp === 'number') {
            state.serverBackupCount = data.totalBackedUp;
            updateBackupBadgeUi();
          }
        }
      } catch {}

      const fresh = [];
      for (const c of candidates) {
        if (state.localBackupMap[c.fileKey] || serverExisting.has(c.fileKey)) {
          skippedCount++;
          state.localBackupMap[c.fileKey] = state.localBackupMap[c.fileKey] || Date.now();
        } else {
          fresh.push(c);
        }
      }
      if (skippedCount > 0) saveLocalBackupMap();
      candidates = fresh;

      if (candidates.length === 0) {
        showToast(t('toastSkipAll', skippedCount));
        return;
      }
      if (skippedCount > 0) {
        showToast(t('toastSkipSome', skippedCount, candidates.length));
      }
    }

    for (const { file, relativePath, fileKey } of candidates) {
      let localThumbUrl = '';
      if (file && file.type && file.type.startsWith('image/') && file.size <= 35 * 1024 * 1024 && isBrowserThumbImage(file.name || '')) {
        try { localThumbUrl = URL.createObjectURL(file); } catch {}
      }
      state.uploads.unshift({
        localId: `${Date.now()}_${Math.random().toString(36).slice(2, 8)}`,
        file,
        localThumbUrl,
        relativePath,
        subdir: extractSubdir(relativePath),
        fileKey,
        name: file.name || `photo_${Date.now()}.jpg`,
        size: file.size || 0,
        uploaded: 0,
        speedBps: 0,
        status: 'queued',
        uploadId: null,
        chunkSize: state.chunkSize,
        totalChunks: 0,
        activeXhrs: new Set(),
        activeSockets: new Set(),
        initAbortController: null,
        liveNote: '',
        error: '',
      });
    }

    renderUploadQueue();
    scheduleUploadWorkers();
  }

  async function scheduleUploadWorkers() {
    if (state.isQueueRunning) return;
    state.isQueueRunning = true;
    els.dropZone?.classList.add('uploading');
    await acquireWakeLock();

    try {
      while (true) {
        const queued = [...state.uploads].reverse().filter((u) => u.status === 'queued');
        if (queued.length === 0) break;

        const first = queued[0];
        if (first.size >= LARGE_FILE_THRESHOLD) {
          // Large file gets 3 dedicated parallel chunk streams to saturate Wi-Fi 6 without crowding RAM
          await uploadSingleFileParallel(first, MAX_PARALLEL_CHUNKS);
        } else {
          // Batch small/medium files (e.g. 200 photos) upload up to 3 files simultaneously!
          const batch = [];
          for (const candidate of queued) {
            if (candidate.size >= LARGE_FILE_THRESHOLD) break;
            batch.push(candidate);
            if (batch.length >= MAX_PARALLEL_SMALL_FILES) break;
          }
          await Promise.all(batch.map((item) => uploadSingleFileParallel(item, 1)));
        }
      }
    } finally {
      state.isQueueRunning = false;
      els.dropZone?.classList.remove('uploading');
      await releaseWakeLock();
      updateQueueSummary();
      renderUploadQueue();
      refreshState();
    }
  }

  function waitForForegroundAndOnline(maxMs = 600000) {
    return new Promise((resolve) => {
      const isReady = () => document.visibilityState !== 'hidden' && navigator.onLine !== false;
      if (isReady()) { resolve(); return; }
      const check = () => {
        if (isReady()) {
          cleanup();
          resolve();
        }
      };
      const cleanup = () => {
        window.removeEventListener('online', check);
        document.removeEventListener('visibilitychange', check);
        clearTimeout(timer);
      };
      const timer = setTimeout(() => { cleanup(); resolve(); }, maxMs);
      window.addEventListener('online', check);
      document.addEventListener('visibilitychange', check);
    });
  }

  async function apiFetchWithRetry(url, optionsFactory, item, maxAttempts = 6, timeoutMs = API_FETCH_TIMEOUT_MS) {
    let lastErr = null;
    for (let attempt = 1; attempt <= maxAttempts; attempt++) {
      if (item.status === 'cancelled' || item.status === 'paused') {
        throw new Error('ABORTED');
      }
      if (document.visibilityState === 'hidden' || navigator.onLine === false) {
        await waitForForegroundAndOnline();
        if (item.status === 'cancelled' || item.status === 'paused') throw new Error('ABORTED');
      }
      const reqCtrl = new AbortController();
      item.initAbortController = reqCtrl;
      const reqTimer = setTimeout(() => {
        try { reqCtrl.abort(); } catch {}
      }, timeoutMs);
      try {
        const opts = optionsFactory(reqCtrl.signal) || {};
        opts.signal = reqCtrl.signal;
        if (!opts.cache) opts.cache = 'no-store';
        const res = await apiFetch(url, opts);
        clearTimeout(reqTimer);
        if (item.initAbortController === reqCtrl) item.initAbortController = null;
        // Retry transient 5xx (e.g. antivirus briefly locking a large video on /complete)
        if (res.status >= 500 && res.status !== 507 && attempt < maxAttempts) {
          const delayMs = Math.min(3500, 450 * Math.pow(1.5, attempt - 1));
          await new Promise((r) => setTimeout(r, delayMs));
          continue;
        }
        return res;
      } catch (err) {
        clearTimeout(reqTimer);
        if (item.initAbortController === reqCtrl) item.initAbortController = null;
        lastErr = err;
        if (err?.message === 'UNAUTHORIZED' || item.status === 'cancelled' || item.status === 'paused') {
          throw err;
        }
        // If iOS backgrounded Safari mid-request, wait for foreground without burning attempt budget
        if (document.visibilityState === 'hidden' || navigator.onLine === false) {
          await waitForForegroundAndOnline();
          attempt--;
          continue;
        }
        if (attempt < maxAttempts) {
          const delayMs = Math.min(3500, 450 * Math.pow(1.5, attempt - 1));
          await new Promise((r) => setTimeout(r, delayMs));
        }
      }
    }
    throw lastErr || new Error(t('errNetLost'));
  }

  async function fetchServerCompletedChunks(uploadId, timeoutMs = 3500) {
    const ctrl = new AbortController();
    const timer = setTimeout(() => { try { ctrl.abort(); } catch {} }, timeoutMs);
    try {
      const url = `/api/upload/${encodeURIComponent(uploadId)}/status?close=1&ts=${Date.now()}`;
      const res = await apiFetch(url, { method: 'GET', cache: 'no-store', signal: ctrl.signal });
      if (res.status === 404) return { sessionLost: true };
      if (!res.ok) return null;
      const data = await res.json().catch(() => null);
      if (data && Array.isArray(data.completedChunks)) {
        return { completedChunks: data.completedChunks };
      }
      return null;
    } catch {
      return null;
    } finally {
      clearTimeout(timer);
    }
  }

  function openUploadWebSocket(item, uploadId, timeoutMs = 5000) {
    return new Promise((resolve, reject) => {
      const proto = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
      const wsUrl = withTokenUrl(`${proto}//${window.location.host}/ws/upload/${encodeURIComponent(uploadId)}`);
      let ws;
      try {
        ws = new WebSocket(wsUrl);
      } catch (err) {
        reject(err);
        return;
      }
      ws.binaryType = 'arraybuffer';
      item.activeSockets.add(ws);

      let settled = false;
      const timer = setTimeout(() => {
        if (settled) return;
        settled = true;
        item.activeSockets.delete(ws);
        try { ws.close(); } catch {}
        const e = new Error('WS_OPEN_TIMEOUT');
        e.isNetworkDrop = true;
        reject(e);
      }, timeoutMs);

      ws.onopen = () => {
        if (settled) return;
        settled = true;
        clearTimeout(timer);
        resolve(ws);
      };
      ws.onerror = () => {
        if (settled) return;
        settled = true;
        clearTimeout(timer);
        item.activeSockets.delete(ws);
        try { ws.close(); } catch {}
        const e = new Error('WS_OPEN_ERROR');
        e.isNetworkDrop = true;
        reject(e);
      };
      ws.onclose = (ev) => {
        if (settled) return;
        settled = true;
        clearTimeout(timer);
        item.activeSockets.delete(ws);
        const e = new Error(`WS_CLOSED_${ev.code || 0}`);
        e.isNetworkDrop = true;
        reject(e);
      };
    });
  }

  function sendChunkOverWebSocket(ws, chunkIdx, startOffset, chunkBuffer, onProgress) {
    return new Promise((resolve, reject) => {
      if (ws.readyState !== WebSocket.OPEN) {
        const e = new Error('WS_NOT_OPEN');
        e.isNetworkDrop = true;
        reject(e);
        return;
      }

      const payloadLen = chunkBuffer.byteLength;
      const packet = new Uint8Array(12 + payloadLen);
      const dv = new DataView(packet.buffer);
      const hi = Math.floor(startOffset / 4294967296);
      const lo = startOffset >>> 0;
      dv.setUint32(0, chunkIdx >>> 0, false);
      dv.setUint32(4, hi >>> 0, false);
      dv.setUint32(8, lo >>> 0, false);
      packet.set(new Uint8Array(chunkBuffer), 12);

      let settled = false;
      let lastProgressAt = performance.now();
      let maxSent = 0;
      let drainedAt = 0;

      const cleanup = () => {
        clearInterval(pollTimer);
        ws.onmessage = null;
        ws.onerror = null;
        ws.onclose = null;
      };

      const fail = (err) => {
        if (settled) return;
        settled = true;
        cleanup();
        reject(err);
      };

      ws.onmessage = (ev) => {
        if (settled) return;
        let msg = null;
        try { msg = JSON.parse(ev.data); } catch {}
        if (!msg || msg.type === 'pong') return;
        if (msg.fatal) {
          const e = new Error(msg.error || 'SESSION_LOST');
          e.httpStatus = 404;
          fail(e);
          return;
        }
        if (msg.ok && msg.chunkIndex === chunkIdx) {
          settled = true;
          cleanup();
          onProgress(payloadLen);
          resolve(msg);
        } else if (msg.ok === false && (msg.chunkIndex === undefined || msg.chunkIndex === chunkIdx)) {
          const e = new Error(msg.error || 'WS_CHUNK_REJECTED');
          e.isNetworkDrop = true;
          fail(e);
        }
      };

      ws.onerror = () => {
        const e = new Error(t('errNetLost'));
        e.isNetworkDrop = true;
        fail(e);
      };

      ws.onclose = () => {
        const e = new Error(t('errNetLost'));
        e.isNetworkDrop = true;
        fail(e);
      };

      const pollTimer = setInterval(() => {
        if (settled) return;
        const now = performance.now();
        const remaining = ws.bufferedAmount || 0;
        const sent = Math.max(0, Math.min(payloadLen, packet.byteLength - remaining));
        if (sent > maxSent) {
          maxSent = sent;
          lastProgressAt = now;
          onProgress(sent);
        }
        if (remaining === 0 && drainedAt === 0) {
          drainedAt = now;
        }
        const stalledSend = remaining > 0 && (now - lastProgressAt > STALL_TIMEOUT_MS);
        const stalledAck = remaining === 0 && drainedAt > 0 && (now - drainedAt > RESPONSE_WAIT_TIMEOUT_MS);
        if (stalledSend || stalledAck) {
          try { ws.close(); } catch {}
          const e = new Error(t('errStall'));
          e.isNetworkDrop = true;
          e.sentBytes = maxSent;
          fail(e);
        }
      }, 80);

      try {
        ws.send(packet);
      } catch (err) {
        const e = new Error(err?.message || t('errNetLost'));
        e.isNetworkDrop = true;
        fail(e);
      }
    });
  }

  async function uploadPendingChunksViaWebSocket(item, pendingChunks, completedSet, chunkExpectedLen, onProgress, onConfirmed) {
    let ws = null;
    let sliceErrorCount = 0;
    let consecutiveChunkStalls = 0;
    let lastFailedChunk = -1;
    let reconnects = 0;

    const closeWs = () => {
      if (!ws) return;
      const cur = ws;
      ws = null;
      item.activeSockets.delete(cur);
      try {
        if (cur.readyState === WebSocket.OPEN || cur.readyState === WebSocket.CONNECTING) {
          cur.close(1000, 'done');
        }
      } catch {}
    };

    try {
      while (pendingChunks.length > 0) {
        if (item.status === 'cancelled' || item.status === 'paused') return { status: 'aborted' };
        if (document.visibilityState === 'hidden' || navigator.onLine === false) {
          closeWs();
          await waitForForegroundAndOnline();
          if (item.status === 'cancelled' || item.status === 'paused') return { status: 'aborted' };
        }

        if (!ws || ws.readyState !== WebSocket.OPEN) {
          closeWs();
          try {
            ws = await openUploadWebSocket(item, item.uploadId, 5000);
          } catch {
            return { status: 'fallback_http' };
          }
          if (item.status === 'cancelled' || item.status === 'paused') {
            closeWs();
            return { status: 'aborted' };
          }
        }

        const chunkIdx = pendingChunks[0];
        if (completedSet.has(chunkIdx)) {
          pendingChunks.shift();
          continue;
        }

        const startOffset = chunkIdx * item.chunkSize;
        const expectedLen = chunkExpectedLen(chunkIdx);
        const endOffset = startOffset + expectedLen;
        const blob = item.file.slice(startOffset, endOffset);

        let readNoteTimer = null;
        try {
          readNoteTimer = setTimeout(() => {
            if (item.status === 'uploading') {
              item.liveNote = t('stReadingChunk', chunkIdx + 1, item.totalChunks);
              updateUploadItemDom(item);
            }
          }, 450);

          const chunkBuffer = await readBlobAsArrayBuffer(blob, expectedLen, CHUNK_READ_TIMEOUT_MS);
          clearTimeout(readNoteTimer);
          readNoteTimer = null;

          if (item.status === 'cancelled' || item.status === 'paused') return { status: 'aborted' };

          await sendChunkOverWebSocket(ws, chunkIdx, startOffset, chunkBuffer, (loaded) => {
            if (loaded > 0 && item.liveNote) item.liveNote = '';
            onProgress(chunkIdx, Math.min(expectedLen, loaded));
          });

          pendingChunks.shift();
          completedSet.add(chunkIdx);
          consecutiveChunkStalls = 0;
          lastFailedChunk = -1;
          item.liveNote = '';
          onConfirmed(chunkIdx, expectedLen);
        } catch (err) {
          clearTimeout(readNoteTimer);
          readNoteTimer = null;
          onProgress(chunkIdx, 0);
          closeWs();

          if (item.status === 'cancelled' || item.status === 'paused') return { status: 'aborted' };
          if (err?.httpStatus === 404) return { status: 'session_lost' };

          if (err?.isSliceReadError) {
            sliceErrorCount++;
            if (chunkIdx > 0 && sliceErrorCount >= 2 && item.size > 0 && item.size <= DIRECT_FALLBACK_MAX_BYTES) {
              return { status: 'fallback_direct' };
            }
            if (sliceErrorCount >= 3) return { status: 'fallback_http' };
            await new Promise((r) => setTimeout(r, 300));
            continue;
          }

          if (document.visibilityState === 'hidden' || navigator.onLine === false) {
            await waitForForegroundAndOnline();
            continue;
          }

          // Auto-sync server state immediately (exact same recovery as manual Pause -> Resume!)
          const synced = await fetchServerCompletedChunks(item.uploadId, 3500);
          if (synced?.sessionLost) return { status: 'session_lost' };
          if (synced?.completedChunks) {
            let skipped = false;
            for (const doneIdx of synced.completedChunks) {
              if (!completedSet.has(doneIdx)) {
                completedSet.add(doneIdx);
                onConfirmed(doneIdx, chunkExpectedLen(doneIdx));
                if (doneIdx === chunkIdx) skipped = true;
              }
            }
            if (skipped) {
              if (pendingChunks[0] === chunkIdx) pendingChunks.shift();
              consecutiveChunkStalls = 0;
              item.liveNote = '';
              continue;
            }
          }

          if (chunkIdx === lastFailedChunk) consecutiveChunkStalls++;
          else {
            lastFailedChunk = chunkIdx;
            consecutiveChunkStalls = 1;
          }

          reconnects++;
          if (consecutiveChunkStalls >= 2 || reconnects >= 4) {
            return { status: 'fallback_http' };
          }

          item.liveNote = t('stRetryingChunk', chunkIdx + 1, item.totalChunks, reconnects + 1);
          updateUploadItemDom(item);
          await new Promise((r) => setTimeout(r, 250 * reconnects));
        }
      }

      return { status: 'done' };
    } finally {
      closeWs();
    }
  }

  async function uploadSingleFileParallel(item, concurrency) {
    if (item.status !== 'queued') return;
    item.status = state.requireConfirm ? 'awaiting_confirm' : 'uploading';
    item.error = '';
    item.liveNote = '';
    item.autoRecoverable = false;
    renderUploadQueue();

    try {
      // Up to 3 full session sync rounds (seamlessly recovers if Windows PC restarted mid-video!)
      for (let syncRound = 1; syncRound <= 3; syncRound++) {
        const initUrl = IS_IOS ? `/api/upload/init?close=1&ts=${Date.now()}` : '/api/upload/init';
        const initRes = await apiFetchWithRetry(initUrl, () => {
          const payload = {
            fileName: item.name,
            totalBytes: item.size,
            fileKey: item.fileKey,
            relativePath: item.relativePath || '',
            source: /iPad/i.test(navigator.userAgent) ? 'iPad' : 'iPhone',
          };
          if (IS_IOS) {
            payload.maxChunkSize = IOS_MAX_CHUNK_SIZE;
          }
          return {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(payload),
          };
        }, item, 6);

        if (item.status === 'cancelled' || item.status === 'paused') return;

        const initData = await initRes.json().catch(() => ({}));
        if (!initRes.ok) {
          throw new Error(initData.error || t('errInitFail', initRes.status));
        }

        if (item.status === 'cancelled') {
          if (initData.uploadId) {
            apiFetch(`/api/upload/${encodeURIComponent(initData.uploadId)}`, { method: 'DELETE' }).catch(() => {});
          }
          return;
        }
        if (item.status === 'paused') return;
        item.status = 'uploading';
        item.liveNote = '';
        renderUploadQueue();

        item.uploadId = initData.uploadId;
        item.chunkSize = initData.chunkSize || state.chunkSize;
        item.totalChunks = initData.totalChunks ?? (item.size === 0 ? 0 : Math.ceil(item.size / item.chunkSize));

        const completedSet = new Set(Array.isArray(initData.completedChunks) ? initData.completedChunks : []);
        const chunkExpectedLen = (idx) => Math.min(item.chunkSize, Math.max(0, item.size - idx * item.chunkSize));

        let confirmedBytes = 0;
        for (const idx of completedSet) {
          confirmedBytes += chunkExpectedLen(idx);
        }
        if (completedSet.size === 0 && typeof initData.receivedBytes === 'number') {
          confirmedBytes = initData.receivedBytes;
        }

        item.uploaded = Math.min(item.size, confirmedBytes);

        if (initData.resumed && confirmedBytes > 0 && item.size > 0 && syncRound === 1) {
          const pct = Math.floor((confirmedBytes / item.size) * 100);
          showToast(t('toastResumed', pct, item.name));
          updateUploadItemDom(item);
        }

        // Build queue of only missing chunk indices
        const pendingChunks = [];
        for (let idx = 0; idx < item.totalChunks; idx++) {
          if (!completedSet.has(idx)) {
            pendingChunks.push(idx);
          }
        }

        const inFlightLoaded = new Map();
        const sessionStartTime = performance.now();
        const sessionStartBytes = confirmedBytes;
        let lastUiTick = 0;
        let fatalError = null;
        let sessionLost = false;
        let fallbackDirectReason = null;
        // On iOS always close HTTP sockets cleanly so CFNetwork never stalls on HTTP/1.1 Keep-Alive reuse
        let forceFreshSocket = IS_IOS;
        let sliceErrorCount = 0;
        let zeroByteStallCount = 0;
        // Dynamic concurrency throttle: if Wi-Fi/iOS resets a socket, gracefully step down to 1 sequential stream
        let activeWorkerLimit = Math.min(Math.max(1, concurrency), Math.max(1, pendingChunks.length));

        const recalcProgress = (force = false) => {
          let inFlightSum = 0;
          for (const v of inFlightLoaded.values()) inFlightSum += v;
          item.uploaded = Math.min(item.size, confirmedBytes + inFlightSum);

          const now = performance.now();
          const elapsedSec = Math.max(0.05, (now - sessionStartTime) / 1000);
          item.speedBps = Math.max(0, item.uploaded - sessionStartBytes) / elapsedSec;

          if (force || now - lastUiTick >= 140) {
            lastUiTick = now;
            updateQueueSummary();
            updateUploadItemDom(item);
          }
        };

        // TIER 1 (Primary on iOS multi-chunk videos): Persistent Binary WebSocket Chunk Tunnel!
        // Uses ONE continuous TCP stream — zero HTTP/1.1 Keep-Alive stalls, zero repeated mDNS lookups.
        if (IS_IOS && pendingChunks.length > 1) {
          const wsResult = await uploadPendingChunksViaWebSocket(
            item,
            pendingChunks,
            completedSet,
            chunkExpectedLen,
            (cIdx, loaded) => {
              if (loaded <= 0) inFlightLoaded.delete(cIdx);
              else inFlightLoaded.set(cIdx, loaded);
              recalcProgress(false);
            },
            (cIdx, len) => {
              inFlightLoaded.delete(cIdx);
              confirmedBytes += len;
              recalcProgress(true);
            }
          );

          if (item.status === 'cancelled' || item.status === 'paused') return;
          if (wsResult.status === 'session_lost') {
            sessionLost = true;
          } else if (wsResult.status === 'fallback_direct') {
            fallbackDirectReason = 'slice_error';
          }
          // If wsResult.status === 'fallback_http', any remaining items in pendingChunks continue via Tier 2 HTTP below!
        }

        const runWorker = async (workerSlot) => {
          while (!fatalError && !sessionLost && !fallbackDirectReason) {
            if (item.status === 'cancelled' || item.status === 'paused') return;
            // Respect adaptive concurrency downgrade cleanly
            if (workerSlot >= activeWorkerLimit) return;
            const chunkIdx = pendingChunks.shift();
            if (chunkIdx === undefined) return;
            if (completedSet.has(chunkIdx)) continue;

            const startOffset = chunkIdx * item.chunkSize;
            const expectedLen = chunkExpectedLen(chunkIdx);
            const endOffset = startOffset + expectedLen;

            let done = false;
            let lastErr = null;
            let attempt = 0;

            while (attempt < MAX_CHUNK_RETRIES) {
              if (fatalError || sessionLost || fallbackDirectReason || item.status === 'cancelled' || item.status === 'paused') return;

              // Never burn retries while iPhone is backgrounded/locked or offline
              if (document.visibilityState === 'hidden' || navigator.onLine === false) {
                await waitForForegroundAndOnline();
                if (item.status === 'cancelled' || item.status === 'paused') return;
              }

              attempt++;
              if (attempt > 1) {
                item.liveNote = t('stRetryingChunk', chunkIdx + 1, item.totalChunks, attempt);
                updateUploadItemDom(item);
              }

              const blob = item.file.slice(startOffset, endOffset);
              inFlightLoaded.set(chunkIdx, 0);

              let readNoteTimer = null;
              try {
                // Show reading indicator only if iOS Photos takes >450ms to materialize the slice
                readNoteTimer = setTimeout(() => {
                  if (item.status === 'uploading' && !fatalError && !sessionLost && !fallbackDirectReason) {
                    item.liveNote = t('stReadingChunk', chunkIdx + 1, item.totalChunks);
                    updateUploadItemDom(item);
                  }
                }, 450);

                // Materialize slice into in-memory ArrayBuffer BEFORE send to bypass WebKit's
                // broken non-zero File.slice Blob IPC streaming deadlock on iOS Safari .mov uploads!
                const chunkBuffer = await readBlobAsArrayBuffer(blob, expectedLen, CHUNK_READ_TIMEOUT_MS);
                clearTimeout(readNoteTimer);
                readNoteTimer = null;

                if (item.status === 'cancelled' || item.status === 'paused') return;

                const useClose = IS_IOS || attempt > 1 || forceFreshSocket;
                // Alternate to fetch() on even retries to bypass any wedged Safari XHR loader state
                if (attempt >= 2 && attempt % 2 === 0) {
                  await sendIndexedChunkFetch(item, chunkIdx, startOffset, chunkBuffer, attempt, useClose);
                  inFlightLoaded.set(chunkIdx, expectedLen);
                } else {
                  await sendIndexedChunkXhr(
                    item,
                    chunkIdx,
                    startOffset,
                    chunkBuffer,
                    attempt,
                    useClose,
                    (loaded) => {
                      if (loaded > 0 && item.liveNote) {
                        item.liveNote = '';
                      }
                      inFlightLoaded.set(chunkIdx, Math.min(expectedLen, loaded));
                      recalcProgress(false);
                    }
                  );
                }

                inFlightLoaded.delete(chunkIdx);
                completedSet.add(chunkIdx);
                confirmedBytes += expectedLen;
                item.liveNote = '';
                recalcProgress(true);
                done = true;
                break;
              } catch (err) {
                clearTimeout(readNoteTimer);
                readNoteTimer = null;
                lastErr = err;
                inFlightLoaded.delete(chunkIdx);
                if (item.status === 'cancelled' || item.status === 'paused') return;

                if (err?.httpStatus === 401) {
                  fatalError = new Error('UNAUTHORIZED');
                  abortAllItemXhrs(item);
                  return;
                }
                if (err?.httpStatus === 404) {
                  // Server restarted or session rotated -> transparently re-init and resume!
                  sessionLost = true;
                  abortAllItemXhrs(item);
                  return;
                }

                // If iOS Photos sandbox refuses non-zero File.slice() reads, seamlessly switch to byte-0 direct stream!
                if (err?.isSliceReadError) {
                  sliceErrorCount++;
                  if (chunkIdx > 0 && sliceErrorCount >= 2 && item.size > 0 && item.size <= DIRECT_FALLBACK_MAX_BYTES) {
                    fallbackDirectReason = 'slice_error';
                    abortAllItemXhrs(item);
                    return;
                  }
                }

                // Step down to 1 sequential stream & force fresh TCP socket after any network drop or stall
                if (err?.isNetworkDrop || err?.httpStatus === 0) {
                  forceFreshSocket = true;
                  if (activeWorkerLimit > 1) {
                    activeWorkerLimit = 1;
                  }

                  // Auto-sync with server (exact same fast recovery as manual Pause -> Resume!)
                  const synced = await fetchServerCompletedChunks(item.uploadId, 3500);
                  if (synced?.sessionLost) {
                    sessionLost = true;
                    abortAllItemXhrs(item);
                    return;
                  }
                  if (synced?.completedChunks && synced.completedChunks.includes(chunkIdx)) {
                    completedSet.add(chunkIdx);
                    confirmedBytes += expectedLen;
                    item.liveNote = '';
                    recalcProgress(true);
                    done = true;
                    break;
                  }

                  if (chunkIdx > 0 && (err?.sentBytes ?? 0) === 0) {
                    zeroByteStallCount++;
                    if (zeroByteStallCount >= 2 && item.size > 0 && item.size <= DIRECT_FALLBACK_MAX_BYTES) {
                      fallbackDirectReason = 'chunk_stall';
                      abortAllItemXhrs(item);
                      return;
                    }
                  }
                }

                // If the failure happened because user locked screen / switched app, pause until back in foreground
                if (document.visibilityState === 'hidden' || navigator.onLine === false) {
                  await waitForForegroundAndOnline();
                  attempt--;
                  continue;
                }

                const delayMs = Math.min(3000, 250 * Math.pow(1.45, attempt - 1));
                await new Promise((r) => setTimeout(r, delayMs));
              }
            }

            if (!done && !fatalError && !sessionLost && !fallbackDirectReason && item.status !== 'cancelled' && item.status !== 'paused') {
              fatalError = lastErr || new Error(t('errChunkFail'));
              abortAllItemXhrs(item);
              return;
            }
          }
        };

        if (!sessionLost && !fallbackDirectReason && pendingChunks.length > 0) {
          await Promise.all(Array.from({ length: activeWorkerLimit }, (_, idx) => runWorker(idx)));
        }

        // Seamless automatic fallback to single-stream byte-0 upload when iOS Safari blocks non-zero slices
        if (fallbackDirectReason && item.status !== 'cancelled' && item.status !== 'paused') {
          const directResult = await uploadDirectStreamFallback(
            item,
            item.uploadId,
            fallbackDirectReason === 'slice_error'
          );
          if (item.status === 'cancelled' || item.status === 'paused') return;
          if (directResult?.ok) {
            item.uploaded = item.size;
            item.liveNote = '';
            item.status = 'done';
            item.autoRecoverable = false;
            item.verifiedHash = !!directResult.verifiedHash;
            recordLocalBackupKey(item.fileKey);
            renderUploadQueue();
            showToast(directResult.verifiedHash ? t('toastSavedHash', item.name) : t('toastSaved', item.name), 'success');
            return;
          }
        }

        if (sessionLost && syncRound < 3 && item.status !== 'cancelled' && item.status !== 'paused') {
          await new Promise((r) => setTimeout(r, 500));
          continue;
        }
        if (fatalError) throw fatalError;
        if (item.status === 'cancelled' || item.status === 'paused') return;

        let expectedSha256 = null;
        if (state.verifySha256) {
          item.liveNote = t('stVerifyingHash');
          updateUploadItemDom(item);
          try {
            expectedSha256 = await computeFileSha256Hex(item.file);
          } catch {}
        }

        const completeUrl = IS_IOS
          ? `/api/upload/${encodeURIComponent(item.uploadId)}/complete?close=1&ts=${Date.now()}`
          : `/api/upload/${encodeURIComponent(item.uploadId)}/complete`;
        const doneRes = await apiFetchWithRetry(
          completeUrl,
          () => (expectedSha256
            ? {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ expectedSha256 }),
              }
            : { method: 'POST' }),
          item,
          6,
          25000
        );

        if (doneRes.status === 404 && syncRound < 3) {
          await new Promise((r) => setTimeout(r, 500));
          continue;
        }

        if (!doneRes.ok) {
          const errData = await doneRes.json().catch(() => ({}));
          throw new Error(errData.error || t('errCompleteFail'));
        }

        item.uploaded = item.size;
        item.liveNote = '';
        item.status = 'done';
        item.autoRecoverable = false;
        item.verifiedHash = !!expectedSha256;
        recordLocalBackupKey(item.fileKey);
        renderUploadQueue();
        showToast(expectedSha256 ? t('toastSavedHash', item.name) : t('toastSaved', item.name), 'success');
        return;
      }

      throw new Error(t('errChunkFail'));
    } catch (err) {
      item.initAbortController = null;
      item.liveNote = '';
      if (item.status !== 'cancelled' && item.status !== 'paused') {
        item.status = 'error';
        const isUnauth = err?.message === 'UNAUTHORIZED';
        item.autoRecoverable = !isUnauth && !!(err?.isNetworkDrop || err?.httpStatus === 0 || navigator.onLine === false);
        item.error = isUnauth ? t('errUnauth') : (err?.message || t('errInterrupted'));
        renderUploadQueue();
      }
    }
  }

  async function sendIndexedChunkFetch(item, chunkIdx, offset, payloadBuffer, attempt, forceClose) {
    const closePart = forceClose ? '&close=1' : '';
    const url = withTokenUrl(
      `/api/upload/${encodeURIComponent(item.uploadId)}/chunk?offset=${offset}&chunkIndex=${chunkIdx}&a=${attempt}${closePart}&via=fetch&ts=${Date.now()}`
    );
    const ctrl = new AbortController();
    item.initAbortController = ctrl;
    const timer = setTimeout(() => { try { ctrl.abort(); } catch {} }, RESPONSE_WAIT_TIMEOUT_MS + STALL_TIMEOUT_MS);
    try {
      const res = await fetch(url, {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        keepalive: false,
        headers: authHeaders({ 'Content-Type': 'application/octet-stream' }),
        body: payloadBuffer,
        signal: ctrl.signal,
      });
      if (!res.ok) {
        const e = new Error(t('errServer', res.status));
        e.httpStatus = res.status;
        e.isNetworkDrop = res.status >= 500 || res.status === 0;
        throw e;
      }
    } catch (err) {
      if (err?.httpStatus !== undefined) throw err;
      const e = new Error(err?.name === 'AbortError' ? t('errStall') : t('errNetLost'));
      e.httpStatus = 0;
      e.isNetworkDrop = true;
      e.sentBytes = 0;
      throw e;
    } finally {
      clearTimeout(timer);
      if (item.initAbortController === ctrl) item.initAbortController = null;
    }
  }

  function sendIndexedChunkXhr(item, chunkIdx, offset, payloadBuffer, attempt, forceClose, onProgress) {
    return new Promise((resolve, reject) => {
      const xhr = new XMLHttpRequest();
      item.activeXhrs.add(xhr);

      const closePart = forceClose ? '&close=1' : '';
      const url = withTokenUrl(
        `/api/upload/${encodeURIComponent(item.uploadId)}/chunk?offset=${offset}&chunkIndex=${chunkIdx}&a=${attempt}${closePart}&ts=${Date.now()}`
      );
      // Use POST instead of PUT to avoid iOS Safari CFNetwork HTTP/1.1 PUT Keep-Alive reuse stalls
      xhr.open('POST', url, true);
      xhr.withCredentials = true;
      xhr.timeout = 0;
      xhr.setRequestHeader('Content-Type', 'application/octet-stream');
      if (state.token) xhr.setRequestHeader('X-AirBridge-Token', state.token);

      let lastActivity = performance.now();
      let uploadDoneAt = 0;
      let sentBytes = 0;
      const stallTimer = setInterval(() => {
        const now = performance.now();
        const stalledSend = uploadDoneAt === 0 && (now - lastActivity > STALL_TIMEOUT_MS);
        const stalledAck = uploadDoneAt > 0 && (now - uploadDoneAt > RESPONSE_WAIT_TIMEOUT_MS);
        if (stalledSend || stalledAck) {
          clearInterval(stallTimer);
          xhr.abort();
          const e = new Error(t('errStall'));
          e.isNetworkDrop = true;
          e.httpStatus = 0;
          e.sentBytes = sentBytes;
          reject(e);
        }
      }, 1000);

      const cleanup = () => {
        clearInterval(stallTimer);
        item.activeXhrs.delete(xhr);
      };

      xhr.upload.onprogress = (ev) => {
        if (ev.loaded > sentBytes) {
          sentBytes = ev.loaded;
          lastActivity = performance.now();
        }
        if (ev.lengthComputable) onProgress(ev.loaded);
      };
      xhr.upload.onload = () => {
        const now = performance.now();
        lastActivity = now;
        uploadDoneAt = now;
      };

      xhr.onload = () => {
        cleanup();
        if (xhr.status >= 200 && xhr.status < 300) {
          resolve();
        } else {
          const e = new Error(t('errServer', xhr.status));
          e.httpStatus = xhr.status;
          e.isNetworkDrop = xhr.status >= 500 || xhr.status === 0;
          e.sentBytes = sentBytes;
          reject(e);
        }
      };
      xhr.onerror = () => {
        cleanup();
        const e = new Error(t('errNetLost'));
        e.httpStatus = 0;
        e.isNetworkDrop = true;
        e.sentBytes = sentBytes;
        reject(e);
      };
      xhr.onabort = () => {
        cleanup();
        const e = new Error(t('errAborted'));
        e.httpStatus = 0;
        e.isNetworkDrop = true;
        e.sentBytes = sentBytes;
        reject(e);
      };
      xhr.send(payloadBuffer);
    });
  }

  async function uploadDirectStreamFallback(item, replaceUploadId, skipClientHash = false) {
    item.liveNote = t('stFallbackDirect');
    item.uploaded = 0;
    item.speedBps = 0;
    updateUploadItemDom(item);
    updateQueueSummary();

    let expectedSha256 = null;
    if (state.verifySha256 && !skipClientHash) {
      try {
        expectedSha256 = await computeFileSha256Hex(item.file);
      } catch {}
    }

    const source = /iPad/i.test(navigator.userAgent) ? 'iPad' : 'iPhone';
    let lastErr = null;
    let replaceIdToSend = replaceUploadId || '';

    for (let attempt = 1; attempt <= 3; attempt++) {
      if (item.status === 'cancelled' || item.status === 'paused') return { ok: false };
      if (document.visibilityState === 'hidden' || navigator.onLine === false) {
        await waitForForegroundAndOnline();
        if (item.status === 'cancelled' || item.status === 'paused') return { ok: false };
      }

      const startTime = performance.now();
      let lastUiTick = 0;

      try {
        await new Promise((resolve, reject) => {
          const xhr = new XMLHttpRequest();
          item.activeXhrs.add(xhr);

          const qs = new URLSearchParams();
          qs.set('filename', item.name);
          qs.set('totalBytes', String(item.size));
          qs.set('source', source);
          qs.set('close', '1');
          qs.set('a', String(attempt));
          qs.set('ts', String(Date.now()));
          if (item.fileKey) qs.set('fileKey', item.fileKey);
          if (item.relativePath) qs.set('relativePath', item.relativePath);
          if (expectedSha256) qs.set('sha256', expectedSha256);
          if (replaceIdToSend) qs.set('replaceUploadId', replaceIdToSend);

          const url = withTokenUrl(`/api/upload/direct?${qs.toString()}`);
          xhr.open('POST', url, true);
          xhr.withCredentials = true;
          xhr.timeout = 0;
          xhr.setRequestHeader('Content-Type', 'application/octet-stream');
          if (state.token) xhr.setRequestHeader('X-AirBridge-Token', state.token);

          let lastActivity = performance.now();
          let sentBytes = 0;
          const stallTimer = setInterval(() => {
            if (performance.now() - lastActivity > 25000) {
              clearInterval(stallTimer);
              xhr.abort();
              const e = new Error(t('errStall'));
              e.isNetworkDrop = true;
              e.httpStatus = 0;
              reject(e);
            }
          }, 2000);

          const cleanup = () => {
            clearInterval(stallTimer);
            item.activeXhrs.delete(xhr);
          };

          xhr.upload.onprogress = (ev) => {
            if (ev.loaded > sentBytes) {
              sentBytes = ev.loaded;
              lastActivity = performance.now();
              if (item.liveNote) item.liveNote = '';
            }
            if (ev.lengthComputable) {
              item.uploaded = Math.min(item.size, ev.loaded);
              const now = performance.now();
              const elapsedSec = Math.max(0.05, (now - startTime) / 1000);
              item.speedBps = item.uploaded / elapsedSec;
              if (now - lastUiTick >= 140) {
                lastUiTick = now;
                updateQueueSummary();
                updateUploadItemDom(item);
              }
            }
          };
          xhr.upload.onload = () => {
            lastActivity = performance.now();
          };

          xhr.onload = () => {
            cleanup();
            if (xhr.status >= 200 && xhr.status < 300) {
              resolve();
            } else {
              let msg = t('errServer', xhr.status);
              try {
                const parsed = JSON.parse(xhr.responseText || '{}');
                if (parsed?.error) msg = parsed.error;
              } catch {}
              const e = new Error(msg);
              e.httpStatus = xhr.status;
              e.isNetworkDrop = xhr.status >= 500 || xhr.status === 0;
              reject(e);
            }
          };
          xhr.onerror = () => {
            cleanup();
            const e = new Error(t('errNetLost'));
            e.httpStatus = 0;
            e.isNetworkDrop = true;
            reject(e);
          };
          xhr.onabort = () => {
            cleanup();
            const e = new Error(t('errAborted'));
            e.httpStatus = 0;
            e.isNetworkDrop = true;
            reject(e);
          };
          xhr.send(item.file);
        });

        item.uploadId = null;
        return { ok: true, verifiedHash: !!expectedSha256 };
      } catch (err) {
        lastErr = err;
        replaceIdToSend = ''; // Already consumed/cancelled on attempt 1
        if (item.status === 'cancelled' || item.status === 'paused') return { ok: false };
        if (err?.httpStatus === 401) throw new Error('UNAUTHORIZED');
        if (err?.httpStatus === 403 || err?.httpStatus === 422 || err?.httpStatus === 507) throw err;
        if (attempt < 3) {
          item.liveNote = t('stFallbackDirect');
          updateUploadItemDom(item);
          await new Promise((r) => setTimeout(r, 900 * attempt));
        }
      }
    }

    throw lastErr || new Error(t('errChunkFail'));
  }

  function abortAllItemXhrs(item) {
    if (item.initAbortController) {
      try { item.initAbortController.abort(); } catch {}
      item.initAbortController = null;
    }
    for (const xhr of Array.from(item.activeXhrs)) {
      try { xhr.abort(); } catch {}
    }
    item.activeXhrs.clear();
    if (item.activeSockets) {
      for (const ws of Array.from(item.activeSockets)) {
        try { ws.close(); } catch {}
      }
      item.activeSockets.clear();
    }
  }

  function revokeUploadThumb(item) {
    if (item && item.localThumbUrl) {
      try { URL.revokeObjectURL(item.localThumbUrl); } catch {}
      item.localThumbUrl = '';
    }
  }

  function pauseUpload(localId) {
    const item = state.uploads.find((u) => u.localId === localId);
    if (!item) return;
    item.status = 'paused';
    abortAllItemXhrs(item);
    renderUploadQueue();
  }

  function resumeUpload(localId) {
    const item = state.uploads.find((u) => u.localId === localId);
    if (!item) return;
    item.status = 'queued';
    item.error = '';
    renderUploadQueue();
    scheduleUploadWorkers();
  }

  function pauseAllUploads() {
    let changed = 0;
    for (const item of state.uploads) {
      if (item.status === 'uploading' || item.status === 'queued' || item.status === 'awaiting_confirm') {
        item.status = 'paused';
        abortAllItemXhrs(item);
        changed++;
      }
    }
    if (changed > 0) {
      hapticTap();
      renderUploadQueue();
      showToast(t('toastPausedAll'));
    }
  }

  function resumeAllUploads() {
    let changed = 0;
    for (const item of state.uploads) {
      if (item.status === 'paused' || item.status === 'error') {
        item.status = 'queued';
        item.error = '';
        changed++;
      }
    }
    if (changed > 0) {
      hapticTap();
      renderUploadQueue();
      scheduleUploadWorkers();
      showToast(t('toastResumedAll'));
    }
  }

  function retryFailedUploads() {
    let changed = 0;
    for (const item of state.uploads) {
      if (item.status === 'error') {
        item.status = 'queued';
        item.error = '';
        changed++;
      }
    }
    if (changed > 0) {
      hapticTap();
      renderUploadQueue();
      scheduleUploadWorkers();
      showToast(t('toastRetryingFailed', changed));
    }
  }

  async function cancelUpload(localId) {
    const item = state.uploads.find((u) => u.localId === localId);
    if (!item) return;
    item.status = 'cancelled';
    abortAllItemXhrs(item);
    revokeUploadThumb(item);
    if (item.uploadId) {
      try { await apiFetch(`/api/upload/${encodeURIComponent(item.uploadId)}`, { method: 'DELETE' }); } catch {}
      item.uploadId = null;
    }
    renderUploadQueue();
  }

  function updateQueueSummary() {
    const activeItems = state.uploads.filter((u) => u.status !== 'cancelled');
    const doneCount = activeItems.filter((u) => u.status === 'done').length;
    const uploadingList = activeItems.filter((u) => u.status === 'uploading');
    const runningOrQueuedCount = activeItems.filter((u) => u.status === 'uploading' || u.status === 'queued' || u.status === 'awaiting_confirm').length;
    const pausedCount = activeItems.filter((u) => u.status === 'paused').length;
    const errorCount = activeItems.filter((u) => u.status === 'error').length;
    const totalBytes = activeItems.reduce((sum, u) => sum + u.size, 0);
    const doneBytes = activeItems.reduce((sum, u) => sum + (u.status === 'done' ? u.size : u.uploaded), 0);

    if (els.sendBadge) {
      els.sendBadge.textContent = String(runningOrQueuedCount);
      els.sendBadge.classList.toggle('hidden', runningOrQueuedCount === 0);
    }

    const showPauseAll = runningOrQueuedCount > 0;
    const showResumeAll = pausedCount > 0;
    const showRetryFailed = errorCount > 0;
    const showClearDone = doneCount > 0;

    els.pauseAllUploadsBtn?.classList.toggle('hidden', !showPauseAll);
    els.resumeAllUploadsBtn?.classList.toggle('hidden', !showResumeAll);
    els.retryFailedUploadsBtn?.classList.toggle('hidden', !showRetryFailed);
    els.clearDoneUploadsBtn?.classList.toggle('hidden', !showClearDone);
    els.queueBatchBar?.classList.toggle('hidden', !(showPauseAll || showResumeAll || showRetryFailed || showClearDone));

    if (uploadingList.length > 0) {
      const combinedSpeed = uploadingList.reduce((sum, u) => sum + (u.speedBps || 0), 0);
      const remainingBytes = Math.max(0, totalBytes - doneBytes);
      const etaSec = combinedSpeed > 0 ? remainingBytes / combinedSpeed : 0;
      const etaText = etaSec > 0 ? t('etaRemain', formatEta(etaSec)) : '';
      const wakeTag = state.wakeLock ? t('tagWake') : '';
      const parallelTag = uploadingList.length > 1
        ? t('tagParallelFiles', uploadingList.length)
        : (uploadingList[0].size >= LARGE_FILE_THRESHOLD ? t('tagParallelChunks') : '');
      els.queueSummaryTitle.textContent = t('queueUploadingTitle', doneCount, activeItems.length);
      els.queueSummarySub.textContent = `${formatBytes(doneBytes)} / ${formatBytes(totalBytes)}${etaText}${parallelTag}${wakeTag}`;
      els.overallSpeedBadge.textContent = formatSpeed(combinedSpeed);
    } else if (activeItems.length > 0) {
      const pausedOrErr = activeItems.filter((u) => u.status === 'paused' || u.status === 'error').length;
      els.queueSummaryTitle.textContent = pausedOrErr > 0
        ? t('queueTitlePaused', doneCount, activeItems.length)
        : t('queueTitleDone', doneCount, activeItems.length);
      els.queueSummarySub.textContent = pausedOrErr > 0
        ? t('queueSubPaused', pausedOrErr)
        : t('queueSubDone', formatBytes(totalBytes));
      els.overallSpeedBadge.textContent = pausedOrErr > 0 ? t('queueBadgePending') : t('queueBadgeDone');
    }
  }

  function updateUploadItemDom(item) {
    const card = document.querySelector(`[data-upload-id="${item.localId}"]`);
    if (!card) return;
    const pct = item.size > 0 ? Math.min(100, (item.uploaded / item.size) * 100) : 100;
    const fill = card.querySelector('.progress-fill');
    const sub = card.querySelector('.item-sub');
    if (fill) fill.style.width = `${pct.toFixed(1)}%`;
    if (sub) {
      if (item.liveNote) {
        sub.textContent = `${formatBytes(item.uploaded)} / ${formatBytes(item.size)} · ${pct.toFixed(0)}% · ${item.liveNote}`;
      } else {
        const eta = item.speedBps > 0 ? formatEta((item.size - item.uploaded) / item.speedBps) : '';
        const etaStr = eta ? t('etaShort', eta) : '';
        sub.textContent = `${formatBytes(item.uploaded)} / ${formatBytes(item.size)} · ${pct.toFixed(0)}% · ${formatSpeed(item.speedBps)}${etaStr}`;
      }
    }
  }

  function renderUploadQueue() {
    updateQueueSummary();
    const statusPriority = {
      uploading: 0,
      awaiting_confirm: 1,
      error: 2,
      paused: 3,
      queued: 4,
      done: 5,
    };
    const visible = state.uploads
      .filter((u) => u.status !== 'cancelled')
      .sort((a, b) => (statusPriority[a.status] ?? 9) - (statusPriority[b.status] ?? 9))
      .slice(0, 30);
    if (visible.length === 0) {
      els.uploadQueueSection.classList.add('hidden');
      return;
    }
    els.uploadQueueSection.classList.remove('hidden');

    els.uploadQueueList.innerHTML = visible.map((u) => {
      const pct = u.size > 0 ? Math.min(100, (u.uploaded / u.size) * 100) : (u.status === 'done' ? 100 : 0);
      let statusLine = '';
      let fillClass = '';
      let actionHtml = '';

      if (u.status === 'queued') {
        statusLine = u.uploaded > 0
          ? `${formatBytes(u.uploaded)} / ${formatBytes(u.size)} · ${t('stResumeWait')}`
          : `${formatBytes(u.size)} · ${t('stQueued')}`;
        actionHtml = `<button class="danger-btn" data-cancel-upload="${u.localId}">${escapeHtml(t('btnCancel'))}</button>`;
      } else if (u.status === 'awaiting_confirm') {
        statusLine = `${formatBytes(u.size)} · ${t('stAwaitingConfirm')}`;
        actionHtml = `<button class="danger-btn" data-cancel-upload="${u.localId}">${escapeHtml(t('btnCancel'))}</button>`;
      } else if (u.status === 'uploading') {
        statusLine = u.liveNote
          ? `${formatBytes(u.uploaded)} / ${formatBytes(u.size)} · ${pct.toFixed(0)}% · ${escapeHtml(u.liveNote)}`
          : `${formatBytes(u.uploaded)} / ${formatBytes(u.size)} · ${pct.toFixed(0)}% · ${formatSpeed(u.speedBps)}`;
        actionHtml = `
          <button class="ghost-btn" data-pause-upload="${u.localId}">${escapeHtml(t('btnPause'))}</button>
          <button class="danger-btn" data-cancel-upload="${u.localId}">${escapeHtml(t('btnCancel'))}</button>`;
      } else if (u.status === 'paused') {
        statusLine = `${formatBytes(u.uploaded)} / ${formatBytes(u.size)} · ${t('stPaused', pct.toFixed(0))}`;
        actionHtml = `
          <button class="pill-btn" data-resume-upload="${u.localId}">${escapeHtml(t('btnResume'))}</button>
          <button class="danger-btn" data-cancel-upload="${u.localId}">${escapeHtml(t('btnCancel'))}</button>`;
      } else if (u.status === 'done') {
        statusLine = `${formatBytes(u.size)} · ${t('stSavedPc')}`;
        fillClass = 'done';
      } else {
        statusLine = `${formatBytes(u.uploaded)} / ${formatBytes(u.size)} · ${escapeHtml(u.error)}`;
        fillClass = 'err';
        actionHtml = `
          <button class="pill-btn" data-resume-upload="${u.localId}">${escapeHtml(t('btnResume'))}</button>
          <button class="danger-btn" data-cancel-upload="${u.localId}">${escapeHtml(t('btnCancel'))}</button>`;
      }

      return `
        <div class="item-card" data-upload-id="${u.localId}">
          <div class="item-row">
            <div class="item-meta">
              ${fileChipHtml(u.name, false, u.localThumbUrl || '')}
              <div class="item-info">
                <div class="item-name">${u.subdir ? `<span class="subdir-tag">${escapeHtml(u.subdir)}</span>` : ''}${escapeHtml(u.name)}</div>
                <div class="item-sub">${statusLine}</div>
              </div>
            </div>
            <div class="item-actions">${actionHtml}</div>
          </div>
          <div class="progress-track">
            <div class="progress-fill ${fillClass}" style="width: ${pct.toFixed(1)}%"></div>
          </div>
        </div>
      `;
    }).join('');
  }

  // ---------- Direct Clipboard Image Send (iPhone -> Windows) ----------

  async function sendClipboardImageBlob(blob, fileNameHint = '') {
    if (!blob) return;
    const ext = (blob.type && blob.type.includes('png')) ? '.png'
      : (blob.type && blob.type.includes('webp')) ? '.webp'
      : '.jpg';
    const name = fileNameHint || `${t('shotDefaultPrefix')}${Date.now()}${ext}`;
    showToast(t('toastSendingShot'));
    try {
      const res = await apiFetch(`/api/clipboard/image?filename=${encodeURIComponent(name)}`, {
        method: 'POST',
        headers: { 'Content-Type': blob.type || 'image/png' },
        body: blob,
      });
      const data = await res.json().catch(() => ({}));
      if (!res.ok) throw new Error(data.error || t('toastShotFail'));
      showToast(t('toastShotSent', data.fileName || name));
      await refreshState();
    } catch (err) {
      showToast(err?.message || t('toastShotFail'));
    }
  }

  // ---------- Render Lists ----------

  function renderReceivedFiles() {
    const allDone = state.receivedFiles.filter((f) => f.status === 'completed');
    els.receivedCountText.textContent = t('receivedCount', allDone.length);

    const q = (state.receivedSearchQuery || '').trim().toLowerCase();
    const done = q
      ? allDone.filter((f) =>
          (f.fileName || '').toLowerCase().includes(q) ||
          (f.source || '').toLowerCase().includes(q) ||
          (f.sha256Hex || '').toLowerCase().includes(q))
      : allDone;

    const sig = JSON.stringify([state.lang, q, done.map((f) => [f.id, f.fileName, f.totalBytes, f.source, f.timestampUnixMs, f.sha256Hex, f.integrityVerified])]);
    if (sig === state.lastReceivedSig) return;
    state.lastReceivedSig = sig;

    if (done.length === 0) {
      els.receivedList.innerHTML = `
        <div class="empty-state">
          <div class="empty-icon">
            <svg width="26" height="26" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
              <path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4M17 8l-5-5-5 5M12 3v12"></path>
            </svg>
          </div>
          <div class="empty-title">${escapeHtml(q ? t('receivedNoMatchTitle') : t('receivedEmptyTitle'))}</div>
          <div class="empty-sub">${escapeHtml(q ? t('receivedNoMatchSub') : t('receivedEmptySub'))}</div>
        </div>`;
      return;
    }

    els.receivedList.innerHTML = done.map((f) => {
      const hashTag = f.sha256Hex
        ? `<span class="hash-pill ${f.integrityVerified ? 'verified' : ''}">${f.integrityVerified ? 'SHA-256 ✓' : `SHA · ${escapeHtml(f.sha256Hex.slice(0, 8))}`}</span>`
        : `<span class="saved-badge">${escapeHtml(t('savedBadge'))}</span>`;
      return `
        <div class="item-card">
          <div class="item-row">
            <div class="item-meta">
              ${fileChipHtml(f.fileName, false)}
              <div class="item-info">
                <div class="item-name">${escapeHtml(f.fileName)}</div>
                <div class="item-sub">${formatBytes(f.totalBytes)} · ${escapeHtml(f.source)} · ${formatTime(f.timestampUnixMs)}</div>
              </div>
            </div>
            ${hashTag}
          </div>
        </div>
      `;
    }).join('');
  }

  function updateMultiSelectBar() {
    const validIds = new Set(state.sharedItems.map((i) => i.id));
    for (const id of Array.from(state.selectedIds)) {
      if (!validIds.has(id)) state.selectedIds.delete(id);
    }

    const showBar = state.selectMode && state.sharedItems.length > 0;
    els.multiSelectBar.classList.toggle('hidden', !showBar);
    els.selectModeBtn.textContent = state.selectMode ? t('btnDone') : t('btnSelect');
    els.gridViewBtn.textContent = state.sharedViewMode === 'grid' ? t('viewList') : t('viewGrid');

    if (showBar) {
      const count = state.selectedIds.size;
      els.selectedCountLabel.textContent = t('selectedCount', count);
      els.selectAllBtn.textContent = count === state.sharedItems.length ? t('deselectAll') : t('selectAll');
      if (count > 0) {
        const idsParam = Array.from(state.selectedIds).join(',');
        els.downloadSelectedBtn.href = withTokenUrl(`/api/files/download-selected.zip?ids=${encodeURIComponent(idsParam)}`);
        els.downloadSelectedBtn.style.opacity = '1';
        els.downloadSelectedBtn.style.pointerEvents = 'auto';
      } else {
        els.downloadSelectedBtn.href = '#';
        els.downloadSelectedBtn.style.opacity = '0.45';
        els.downloadSelectedBtn.style.pointerEvents = 'none';
      }
    }
  }

  function renderSharedItems() {
    const items = state.sharedItems;
    if (items.length > 0) {
      els.sharedBadge.textContent = String(items.length);
      els.sharedBadge.classList.remove('hidden');
      els.gridViewBtn.classList.remove('hidden');
      els.selectModeBtn.classList.remove('hidden');
    } else {
      els.sharedBadge.classList.add('hidden');
      els.gridViewBtn.classList.add('hidden');
      els.selectModeBtn.classList.add('hidden');
      state.selectMode = false;
      state.selectedIds.clear();
    }

    if (items.length > 1 && !state.selectMode) {
      els.downloadAllBtn.href = withTokenUrl('/api/files/download-all.zip');
      els.downloadAllBtn.classList.remove('hidden');
    } else {
      els.downloadAllBtn.classList.add('hidden');
    }

    updateMultiSelectBar();

    const sig = JSON.stringify({
      lang: state.lang,
      view: state.sharedViewMode,
      selMode: state.selectMode,
      sel: Array.from(state.selectedIds).sort(),
      tok: state.token,
      items: items.map((i) => [i.id, i.name, i.sizeBytes, i.fileCount, i.downloadCount]),
    });
    if (sig === state.lastSharedSig) return;
    state.lastSharedSig = sig;

    if (items.length === 0) {
      els.sharedList.className = 'stack';
      els.sharedList.innerHTML = `
        <div class="empty-state">
          <div class="empty-icon">
            <svg width="26" height="26" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
              <path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4M7 10l5 5 5-5M12 15V3"></path>
            </svg>
          </div>
          <div class="empty-title">${escapeHtml(t('sharedEmptyTitle'))}</div>
          <div class="empty-sub">${escapeHtml(t('sharedEmptySub'))}</div>
        </div>`;
      return;
    }

    if (state.sharedViewMode === 'grid') {
      els.sharedList.className = 'shared-grid';
      els.sharedList.innerHTML = items.map((item) => {
        const downloadUrl = withTokenUrl(`/api/files/${encodeURIComponent(item.id)}/download`);
        const thumbUrl = (!item.isDirectory && isBrowserThumbImage(item.name))
          ? withTokenUrl(`/api/files/${encodeURIComponent(item.id)}/download?inline=1`)
          : '';
        const selected = state.selectedIds.has(item.id);
        const checkHtml = state.selectMode
          ? `<div class="select-ring grid-check-pos ${selected ? 'checked' : ''}">${selected ? '✓' : ''}</div>`
          : '';
        const mediaInner = thumbUrl
          ? `<img loading="lazy" src="${thumbUrl}" alt="${escapeHtml(item.name)}" />`
          : fileChipHtml(item.name, item.isDirectory).replace('file-chip', 'file-chip big-chip');

        const tapAction = state.selectMode
          ? ''
          : (item.isDirectory
            ? `data-open-folder="${escapeHtml(item.id)}"`
            : (item.canPreview ? `data-preview-id="${escapeHtml(item.id)}"` : ''));

        const footerAction = state.selectMode
          ? ''
          : `<a class="primary-btn small-btn full-width" href="${downloadUrl}">${escapeHtml(item.isDirectory ? t('btnZipDownload') : t('btnDownloadSave'))}</a>`;

        return `
          <div class="grid-card ${selected ? 'selected' : ''}" ${state.selectMode ? `data-toggle-select="${escapeHtml(item.id)}"` : ''}>
            ${checkHtml}
            <div class="grid-media" ${tapAction}>${mediaInner}</div>
            <div class="grid-footer">
              <div class="item-name">${escapeHtml(item.name)}</div>
              <div class="item-sub">${item.isDirectory ? escapeHtml(t('gridFolderMeta', item.fileCount)) : ''}${formatBytes(item.sizeBytes)}</div>
              ${footerAction}
            </div>
          </div>
        `;
      }).join('');
      return;
    }

    els.sharedList.className = 'stack';
    els.sharedList.innerHTML = items.map((item) => {
      const downloadUrl = withTokenUrl(`/api/files/${encodeURIComponent(item.id)}/download`);
      const thumbUrl = (!item.isDirectory && isBrowserThumbImage(item.name))
        ? withTokenUrl(`/api/files/${encodeURIComponent(item.id)}/download?inline=1`)
        : '';
      const selected = state.selectedIds.has(item.id);

      const sub = item.isDirectory
        ? t('folderSub', item.fileCount, formatBytes(item.sizeBytes))
        : t('fileSub', formatBytes(item.sizeBytes), item.downloadCount);

      let buttons = '';
      if (state.selectMode) {
        buttons = `<div class="select-ring ${selected ? 'checked' : ''}">${selected ? '✓' : ''}</div>`;
      } else if (item.isDirectory) {
        buttons = `
          <button class="ghost-btn" data-open-folder="${escapeHtml(item.id)}">${escapeHtml(t('btnView'))}</button>
          <a class="primary-btn small-btn" href="${downloadUrl}">${escapeHtml(t('btnZip'))}</a>
        `;
      } else {
        const previewBtn = item.canPreview
          ? `<button class="ghost-btn" data-preview-id="${escapeHtml(item.id)}">${escapeHtml(t('btnPreview'))}</button>`
          : '';
        buttons = `
          ${previewBtn}
          <a class="primary-btn small-btn" href="${downloadUrl}">${escapeHtml(t('btnDownload'))}</a>
        `;
      }

      const thumbTrigger = (!state.selectMode && thumbUrl) ? `data-preview-id="${escapeHtml(item.id)}" style="cursor:pointer"` : '';

      return `
        <div class="item-card ${selected ? 'selected' : ''}" ${state.selectMode ? `data-toggle-select="${escapeHtml(item.id)}" style="cursor:pointer"` : ''}>
          <div class="item-row">
            <div class="item-meta" ${thumbTrigger}>
              ${fileChipHtml(item.name, item.isDirectory, thumbUrl)}
              <div class="item-info">
                <div class="item-name">${escapeHtml(item.name)}</div>
                <div class="item-sub">${escapeHtml(sub)}</div>
              </div>
            </div>
            <div class="item-actions">${buttons}</div>
          </div>
        </div>
      `;
    }).join('');
  }

  function renderTextMessages() {
    const list = state.textMessages;
    els.textCountText.textContent = t('textCount', list.length);

    const sig = JSON.stringify([state.lang, list.map((m) => [m.id, m.content, m.sender, m.createdAtUnixMs])]);
    if (sig === state.lastTextSig) return;
    state.lastTextSig = sig;

    if (list.length === 0) {
      els.textList.innerHTML = `
        <div class="empty-state">
          <div class="empty-icon">
            <svg width="26" height="26" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
              <rect x="8" y="2" width="8" height="4" rx="1"></rect>
              <path d="M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"></path>
            </svg>
          </div>
          <div class="empty-title">${escapeHtml(t('textEmptyTitle'))}</div>
          <div class="empty-sub">${escapeHtml(t('textEmptySub'))}</div>
        </div>`;
      return;
    }

    els.textList.innerHTML = list.map((m) => `
      <div class="item-card ${m.sender === 'Windows' ? 'from-pc' : ''}">
        <div class="row-between">
          <span class="muted small strong">${m.sender === 'Windows' ? escapeHtml(t('fromWindows')) : escapeHtml(m.sender)} · ${formatTime(m.createdAtUnixMs)}</span>
          <div class="item-actions">
            <button class="pill-btn" data-copy-text-id="${escapeHtml(m.id)}">${escapeHtml(t('btnCopy'))}</button>
            <button class="danger-btn" data-delete-text-id="${escapeHtml(m.id)}">${escapeHtml(t('btnDelete'))}</button>
          </div>
        </div>
        <div class="text-body tap-copy" data-tap-copy-id="${escapeHtml(m.id)}">${linkify(m.content)}</div>
      </div>
    `).join('');
  }

  // ---------- Shared Read-Only Library Browser (Feature 3) ----------

  function updateLibraryRootsUi(rootsChanged) {
    const roots = state.libraryRoots || [];
    if (els.libraryBadge) {
      els.libraryBadge.textContent = String(roots.length);
      els.libraryBadge.classList.toggle('hidden', roots.length === 0);
    }

    if (roots.length === 0) {
      state.libActiveRootId = '';
      state.libCurrentPath = '';
      state.libEntries = [];
      els.libraryRootPills?.classList.add('hidden');
      els.libraryControls?.classList.add('hidden');
      els.libViewBtn?.classList.add('hidden');
      els.libZipCurBtn?.classList.add('hidden');
      if (els.libSubtitle) els.libSubtitle.textContent = t('librarySub');
      if (els.libraryEntryList) {
        els.libraryEntryList.className = 'stack';
        els.libraryEntryList.innerHTML = `
          <div class="empty-state">
            <div class="empty-icon">
              <svg width="26" height="26" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
                <path d="M3 7a2 2 0 0 1 2-2h4.6a2 2 0 0 1 1.4.6l1.4 1.4a2 2 0 0 0 1.4.6H19a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V7z"></path>
              </svg>
            </div>
            <div class="empty-title">${escapeHtml(t('libraryEmptyTitle'))}</div>
            <div class="empty-sub">${escapeHtml(t('libraryEmptySub'))}</div>
          </div>`;
      }
      return;
    }

    const activeStillExists = roots.some((r) => r.id === state.libActiveRootId);
    if (!activeStillExists) {
      state.libActiveRootId = roots[0].id;
      state.libCurrentPath = '';
      state.libSearchQuery = '';
      if (els.librarySearchInput) els.librarySearchInput.value = '';
    }

    els.libraryRootPills.classList.remove('hidden');
    els.libraryControls.classList.remove('hidden');
    els.libViewBtn.classList.remove('hidden');
    els.libZipCurBtn.classList.remove('hidden');

    els.libraryRootPills.innerHTML = roots.map((r) => `
      <button type="button" class="root-pill ${r.id === state.libActiveRootId ? 'active' : ''}" data-lib-root="${escapeHtml(r.id)}">
        📁 ${escapeHtml(r.name)}
      </button>
    `).join('');

    if (rootsChanged || state.libEntries.length === 0) {
      browseLibrary(state.libActiveRootId, state.libCurrentPath, state.libSearchQuery);
    }
  }

  async function browseLibrary(rootId, relPath = '', searchQuery = '') {
    if (!rootId) return;
    state.libActiveRootId = rootId;
    state.libCurrentPath = relPath || '';
    state.libSearchQuery = (searchQuery || '').trim();

    els.libraryRootPills.querySelectorAll('.root-pill').forEach((btn) => {
      btn.classList.toggle('active', btn.dataset.libRoot === rootId);
    });
    if (els.librarySearchClearBtn) {
      els.librarySearchClearBtn.classList.toggle('hidden', !state.libSearchQuery);
    }

    try {
      const qs = new URLSearchParams();
      if (state.libCurrentPath) qs.set('path', state.libCurrentPath);
      if (state.libSearchQuery) qs.set('q', state.libSearchQuery);
      const res = await apiFetch(`/api/library/${encodeURIComponent(rootId)}/browse?${qs.toString()}`);
      if (!res.ok) throw new Error();
      const data = await res.json();
      state.libCurrentPath = data.currentPath || '';
      state.libEntries = data.entries || [];
      state.libTruncated = !!data.truncated;
      renderLibraryView(data.rootName || t('libraryDefaultName'));
    } catch {
      els.libraryEntryList.className = 'stack';
      els.libraryEntryList.innerHTML = `<div class="empty-state"><div class="empty-title">${escapeHtml(t('libReadErrTitle'))}</div><div class="empty-sub">${escapeHtml(t('libReadErrSub'))}</div></div>`;
    }
  }

  function renderLibraryView(rootName) {
    els.libViewBtn.textContent = state.libViewMode === 'grid' ? t('viewList') : t('viewGrid');
    const zipQs = state.libCurrentPath ? `?path=${encodeURIComponent(state.libCurrentPath)}` : '';
    els.libZipCurBtn.href = withTokenUrl(`/api/library/${encodeURIComponent(state.libActiveRootId)}/zip${zipQs}`);

    // Breadcrumbs
    const segs = state.libCurrentPath ? state.libCurrentPath.split('/').filter(Boolean) : [];
    const crumbParts = [
      `<button type="button" class="crumb-btn ${segs.length === 0 ? 'current' : ''}" data-lib-crumb="">${escapeHtml(rootName)}</button>`,
    ];
    let acc = '';
    segs.forEach((seg, i) => {
      acc = acc ? `${acc}/${seg}` : seg;
      const isLast = i === segs.length - 1;
      crumbParts.push('<span class="crumb-sep">›</span>');
      crumbParts.push(
        `<button type="button" class="crumb-btn ${isLast ? 'current' : ''}" data-lib-crumb="${escapeHtml(acc)}">${escapeHtml(seg)}</button>`
      );
    });
    els.libraryBreadcrumbs.innerHTML = crumbParts.join('');

    const entries = state.libEntries;
    if (els.libSubtitle) {
      const truncHint = state.libTruncated ? t('libTruncHint') : '';
      els.libSubtitle.textContent = state.libSearchQuery
        ? t('libSearchSummary', state.libSearchQuery, entries.length, truncHint)
        : t('libBrowseSummary', entries.length, truncHint);
    }

    if (entries.length === 0) {
      els.libraryEntryList.className = 'stack';
      els.libraryEntryList.innerHTML = `
        <div class="empty-state">
          <div class="empty-title">${escapeHtml(state.libSearchQuery ? t('libNoMatchTitle') : t('libDirEmptyTitle'))}</div>
          <div class="empty-sub">${escapeHtml(state.libSearchQuery ? t('libNoMatchSub') : t('libDirEmptySub'))}</div>
        </div>`;
      return;
    }

    const buildFileUrl = (relPath, inline) => {
      const q = `path=${encodeURIComponent(relPath)}${inline ? '&inline=1' : ''}`;
      return withTokenUrl(`/api/library/${encodeURIComponent(state.libActiveRootId)}/file?${q}`);
    };
    const buildDirZipUrl = (relPath) =>
      withTokenUrl(`/api/library/${encodeURIComponent(state.libActiveRootId)}/zip?path=${encodeURIComponent(relPath)}`);

    if (state.libViewMode === 'grid') {
      els.libraryEntryList.className = 'shared-grid';
      els.libraryEntryList.innerHTML = entries.map((e, idx) => {
        if (e.isDirectory) {
          return `
            <div class="grid-card">
              <div class="grid-media" data-lib-open-dir="${escapeHtml(e.relativePath)}">
                ${fileChipHtml(e.name, true).replace('file-chip', 'file-chip big-chip')}
              </div>
              <div class="grid-footer">
                <div class="item-name">${escapeHtml(e.name)}</div>
                <div class="item-sub">${escapeHtml(t('libFolder'))}</div>
                <button type="button" class="ghost-btn small-btn full-width" data-lib-open-dir="${escapeHtml(e.relativePath)}">${escapeHtml(t('libOpenDir'))}</button>
              </div>
            </div>`;
        }
        const dlUrl = buildFileUrl(e.relativePath, false);
        const thumbUrl = e.isThumbImage ? buildFileUrl(e.relativePath, true) : '';
        const mediaInner = thumbUrl
          ? `<img loading="lazy" src="${thumbUrl}" alt="${escapeHtml(e.name)}" />`
          : fileChipHtml(e.name, false).replace('file-chip', 'file-chip big-chip');
        return `
          <div class="grid-card">
            <div class="grid-media" ${e.canPreview ? `data-lib-preview-idx="${idx}"` : ''}>${mediaInner}</div>
            <div class="grid-footer">
              <div class="item-name">${escapeHtml(e.name)}</div>
              <div class="item-sub">${formatBytes(e.sizeBytes)}</div>
              <a class="primary-btn small-btn full-width" href="${dlUrl}">${escapeHtml(t('btnDownloadSave'))}</a>
            </div>
          </div>`;
      }).join('');
      return;
    }

    els.libraryEntryList.className = 'stack';
    els.libraryEntryList.innerHTML = entries.map((e, idx) => {
      if (e.isDirectory) {
        return `
          <div class="item-card">
            <div class="item-row">
              <div class="item-meta" data-lib-open-dir="${escapeHtml(e.relativePath)}" style="cursor:pointer">
                ${fileChipHtml(e.name, true)}
                <div class="item-info">
                  <div class="item-name">${escapeHtml(e.name)}</div>
                  <div class="item-sub">${state.libSearchQuery ? escapeHtml(e.relativePath) : escapeHtml(t('libFolderEnter'))}</div>
                </div>
              </div>
              <div class="item-actions">
                <button type="button" class="ghost-btn" data-lib-open-dir="${escapeHtml(e.relativePath)}">${escapeHtml(t('libEnter'))}</button>
                <a class="primary-btn small-btn" href="${buildDirZipUrl(e.relativePath)}">${escapeHtml(t('btnZip'))}</a>
              </div>
            </div>
          </div>`;
      }

      const dlUrl = buildFileUrl(e.relativePath, false);
      const thumbUrl = e.isThumbImage ? buildFileUrl(e.relativePath, true) : '';
      const isVideo = (e.mimeType || '').startsWith('video/');
      const previewLabel = isVideo ? t('btnPlay') : t('btnPreview');
      const previewBtn = e.canPreview
        ? `<button type="button" class="ghost-btn" data-lib-preview-idx="${idx}">${escapeHtml(previewLabel)}</button>`
        : '';
      const subPath = state.libSearchQuery ? `${extractSubdir(e.relativePath) || t('libRootName')} · ` : '';

      return `
        <div class="item-card">
          <div class="item-row">
            <div class="item-meta" ${e.canPreview ? `data-lib-preview-idx="${idx}" style="cursor:pointer"` : ''}>
              ${fileChipHtml(e.name, false, thumbUrl)}
              <div class="item-info">
                <div class="item-name">${escapeHtml(e.name)}</div>
                <div class="item-sub">${escapeHtml(subPath)}${formatBytes(e.sizeBytes)}</div>
              </div>
            </div>
            <div class="item-actions">
              ${previewBtn}
              <a class="primary-btn small-btn" href="${dlUrl}">${escapeHtml(t('btnDownload'))}</a>
            </div>
          </div>
        </div>`;
    }).join('');
  }

  // ---------- Folder Sheet & Preview Modal ----------

  async function openFolderModal(sharedId) {
    try {
      const res = await apiFetch(`/api/files/${encodeURIComponent(sharedId)}/entries`);
      if (!res.ok) throw new Error();
      const data = await res.json();
      els.folderModalTitle.textContent = t('folderModalTitleFmt', data.name, data.files.length);
      if (!data.files.length) {
        els.folderModalList.innerHTML = `<div class="empty-state"><div class="empty-title">${escapeHtml(t('folderModalEmpty'))}</div></div>`;
      } else {
        els.folderModalList.innerHTML = data.files.map((f) => {
          const url = withTokenUrl(`/api/files/${encodeURIComponent(sharedId)}/entry?path=${encodeURIComponent(f.relativePath)}`);
          return `
            <div class="item-card">
              <div class="item-row">
                <div class="item-meta">
                  ${fileChipHtml(f.name, false)}
                  <div class="item-info">
                    <div class="item-name">${escapeHtml(f.relativePath)}</div>
                    <div class="item-sub">${formatBytes(f.sizeBytes)}</div>
                  </div>
                </div>
                <a class="primary-btn small-btn" href="${url}">${escapeHtml(t('btnDownload'))}</a>
              </div>
            </div>
          `;
        }).join('');
      }
      els.folderModal.classList.remove('hidden');
    } catch {
      showToast(t('folderModalErr'));
    }
  }

  function openPreviewModal(sharedId) {
    const gallery = state.sharedItems
      .filter((x) => !x.isDirectory && x.canPreview)
      .map((x) => ({
        id: x.id,
        name: x.name,
        mimeType: x.mimeType,
        inlineUrl: withTokenUrl(`/api/files/${encodeURIComponent(x.id)}/download?inline=1`),
        downloadUrl: withTokenUrl(`/api/files/${encodeURIComponent(x.id)}/download`),
      }));
    const idx = gallery.findIndex((x) => x.id === sharedId);
    if (idx < 0) return;
    openGalleryAt(gallery, idx);
  }

  function openGalleryAt(gallery, index) {
    if (!gallery || gallery.length === 0) return;
    state.previewGallery = gallery;
    state.previewIndex = Math.max(0, Math.min(gallery.length - 1, index));
    renderCurrentPreviewSlide();
    els.previewModal.classList.remove('hidden');
  }

  function renderCurrentPreviewSlide() {
    const item = state.previewGallery[state.previewIndex];
    if (!item) return;
    state.previewZoomed = false;
    els.previewTitle.textContent = item.name;
    els.previewDownloadLink.href = item.downloadUrl;

    const total = state.previewGallery.length;
    if (els.previewCounter) {
      els.previewCounter.textContent = `${state.previewIndex + 1} / ${total}`;
      els.previewCounter.classList.toggle('hidden', total <= 1);
    }
    els.previewPrevBtn?.classList.toggle('hidden', total <= 1);
    els.previewNextBtn?.classList.toggle('hidden', total <= 1);

    const mime = (item.mimeType || '').toLowerCase();
    if (mime.startsWith('image/')) {
      els.previewBody.innerHTML = `<img src="${item.inlineUrl}" alt="${escapeHtml(item.name)}" />`;
    } else if (mime.startsWith('video/')) {
      els.previewBody.innerHTML = `<video src="${item.inlineUrl}" controls playsinline autoplay></video>`;
    } else if (mime.startsWith('audio/')) {
      els.previewBody.innerHTML = `<audio src="${item.inlineUrl}" controls autoplay style="width:100%;margin:20px;"></audio>`;
    } else {
      els.previewBody.innerHTML = `<iframe src="${item.inlineUrl}"></iframe>`;
    }
  }

  function stepPreviewGallery(delta) {
    const total = state.previewGallery.length;
    if (total <= 1) return;
    state.previewIndex = (state.previewIndex + delta + total) % total;
    hapticTap(6);
    renderCurrentPreviewSlide();
  }

  function togglePreviewImageZoom() {
    const img = els.previewBody?.querySelector('img');
    if (!img) return;
    state.previewZoomed = !state.previewZoomed;
    img.classList.toggle('zoomed', state.previewZoomed);
    hapticTap(6);
  }

  // Recursive DataTransferItem folder traversal for desktop/iPadOS folder drag-and-drop
  async function extractDroppedFilePairs(dataTransfer) {
    const items = Array.from(dataTransfer?.items || []);
    const hasEntries = items.some((it) => typeof it.webkitGetAsEntry === 'function');
    if (!hasEntries) {
      return Array.from(dataTransfer?.files || []).map((f) => ({
        file: f,
        relativePath: f.webkitRelativePath || '',
      }));
    }

    const pairs = [];
    const readEntry = (entry, prefix) => new Promise((resolve) => {
      if (!entry) { resolve(); return; }
      if (entry.isFile) {
        entry.file((file) => {
          pairs.push({ file, relativePath: prefix ? `${prefix}/${file.name}` : file.name });
          resolve();
        }, () => resolve());
      } else if (entry.isDirectory) {
        const reader = entry.createReader();
        const dirPrefix = prefix ? `${prefix}/${entry.name}` : entry.name;
        const readBatch = () => {
          reader.readEntries(async (entries) => {
            if (!entries || entries.length === 0) { resolve(); return; }
            for (const child of entries) {
              await readEntry(child, dirPrefix);
            }
            readBatch();
          }, () => resolve());
        };
        readBatch();
      } else {
        resolve();
      }
    });

    for (const item of items) {
      const entry = item.webkitGetAsEntry?.();
      if (entry) {
        await readEntry(entry, '');
      }
    }
    return pairs;
  }

  function closePreviewModal() {
    els.previewBody.innerHTML = '';
    state.previewGallery = [];
    state.previewZoomed = false;
    els.previewModal.classList.add('hidden');
  }

  function isAnyModalOpen() {
    return (
      !els.pinModal.classList.contains('hidden') ||
      !els.folderModal.classList.contains('hidden') ||
      !els.previewModal.classList.contains('hidden') ||
      (els.shortcutModal && !els.shortcutModal.classList.contains('hidden'))
    );
  }

  // ---------- Unified Tab Switcher & Touch Gestures ----------

  const TAB_ORDER = ['send', 'receive', 'library', 'text'];

  function switchTab(target, slideDir = '') {
    const idx = TAB_ORDER.indexOf(target);
    if (idx < 0) return;
    if (state.activeTab === target && !slideDir) return;
    state.activeTab = target;
    hapticTap(6);
    if (els.dockTabbar) els.dockTabbar.style.setProperty('--active-idx', String(idx));
    document.querySelectorAll('.tab-btn').forEach((b) => b.classList.toggle('active', b.dataset.tab === target));
    document.querySelectorAll('.tab-panel').forEach((p) => {
      const isTarget = p.id === `tab-${target}`;
      p.classList.remove('slide-left', 'slide-right');
      p.classList.toggle('active', isTarget);
      if (isTarget && slideDir) {
        p.classList.add(slideDir === 'left' ? 'slide-left' : 'slide-right');
      }
    });
  }

  document.querySelectorAll('.tab-btn').forEach((btn) => {
    btn.addEventListener('click', () => {
      const target = btn.dataset.tab;
      const curIdx = TAB_ORDER.indexOf(state.activeTab);
      const nextIdx = TAB_ORDER.indexOf(target);
      const dir = nextIdx > curIdx ? 'left' : (nextIdx < curIdx ? 'right' : '');
      switchTab(target, dir);
    });
  });

  // Tap Brand Title to smoothly scroll back to top (iOS status-bar feel)
  els.brandHeader?.addEventListener('click', () => {
    window.scrollTo({ top: 0, behavior: 'smooth' });
  });

  // Tap Connection Pill to manually refresh & reconnect immediately
  els.wsBadge?.addEventListener('click', async () => {
    hapticTap();
    state.kickedByHost = false;
    if (state.authenticated || !state.requirePin) {
      connectWebSocket();
      await refreshState();
      if (state.activeTab === 'library' && state.libActiveRootId) {
        await browseLibrary(state.libActiveRootId, state.libCurrentPath, state.libSearchQuery);
      }
      showToast(t('toastRefreshed'), 'success');
    } else {
      bootstrap();
    }
  });

  // Horizontal Swipe Between Tabs + Pull-to-Refresh on Mobile Touch
  if (els.mainContent) {
    let tStartX = 0;
    let tStartY = 0;
    let tStartTime = 0;
    let isPtrDragging = false;
    let ptrPullDist = 0;
    let ptrRefreshing = false;
    let ignoreSwipe = false;

    els.mainContent.addEventListener('touchstart', (e) => {
      if (e.touches.length !== 1 || isAnyModalOpen()) {
        ignoreSwipe = true;
        return;
      }
      const tgt = e.target;
      ignoreSwipe = !!(tgt && tgt.closest('.root-pills, input, textarea, select, video, audio'));
      tStartX = e.touches[0].clientX;
      tStartY = e.touches[0].clientY;
      tStartTime = Date.now();
      isPtrDragging = false;
      ptrPullDist = 0;
    }, { passive: true });

    els.mainContent.addEventListener('touchmove', (e) => {
      if (ignoreSwipe || ptrRefreshing || e.touches.length !== 1 || isAnyModalOpen()) return;
      const dx = e.touches[0].clientX - tStartX;
      const dy = e.touches[0].clientY - tStartY;

      // Pull-to-refresh only when scrolled to top and dragging cleanly downward
      if (window.scrollY <= 0 && dy > 10 && dy > Math.abs(dx) * 1.45) {
        isPtrDragging = true;
        ptrPullDist = Math.min(82, (dy - 10) * 0.48);
        if (els.ptrIndicator) {
          els.ptrIndicator.classList.add('dragging');
          els.ptrIndicator.style.height = `${ptrPullDist}px`;
          const ready = ptrPullDist >= 52;
          els.ptrIndicator.classList.toggle('ready', ready);
          if (els.ptrText) els.ptrText.textContent = ready ? t('ptrRelease') : t('ptrPull');
          if (els.ptrIcon) els.ptrIcon.textContent = '↓';
        }
      }
    }, { passive: true });

    els.mainContent.addEventListener('touchend', async (e) => {
      if (isPtrDragging && els.ptrIndicator) {
        els.ptrIndicator.classList.remove('dragging');
        if (ptrPullDist >= 52 && !ptrRefreshing) {
          ptrRefreshing = true;
          hapticTap(12);
          els.ptrIndicator.classList.remove('ready');
          els.ptrIndicator.classList.add('loading');
          els.ptrIndicator.style.height = '48px';
          if (els.ptrIcon) els.ptrIcon.textContent = '↻';
          if (els.ptrText) els.ptrText.textContent = t('ptrLoading');
          try {
            await refreshState();
            if (state.activeTab === 'library' && state.libActiveRootId) {
              await browseLibrary(state.libActiveRootId, state.libCurrentPath, state.libSearchQuery);
            }
          } catch {}
          els.ptrIndicator.classList.remove('loading');
          if (els.ptrIcon) els.ptrIcon.textContent = '✓';
          if (els.ptrText) els.ptrText.textContent = t('ptrDone');
          setTimeout(() => {
            if (els.ptrIndicator) els.ptrIndicator.style.height = '0px';
            ptrRefreshing = false;
          }, 520);
        } else {
          els.ptrIndicator.classList.remove('ready');
          els.ptrIndicator.style.height = '0px';
        }
        isPtrDragging = false;
        return;
      }

      if (ignoreSwipe || isAnyModalOpen() || !e.changedTouches.length) return;
      const dx = e.changedTouches[0].clientX - tStartX;
      const dy = e.changedTouches[0].clientY - tStartY;
      const dt = Date.now() - tStartTime;
      if (dt < 550 && Math.abs(dx) > 66 && Math.abs(dx) > Math.abs(dy) * 1.65) {
        const curIdx = TAB_ORDER.indexOf(state.activeTab);
        if (dx < 0 && curIdx < TAB_ORDER.length - 1) {
          switchTab(TAB_ORDER[curIdx + 1], 'left');
        } else if (dx > 0 && curIdx > 0) {
          switchTab(TAB_ORDER[curIdx - 1], 'right');
        }
      }
    }, { passive: true });
  }

  // Media Lightbox Navigation, Double-Tap Zoom & Swipe Slides
  els.previewPrevBtn?.addEventListener('click', (e) => {
    e.stopPropagation();
    stepPreviewGallery(-1);
  });
  els.previewNextBtn?.addEventListener('click', (e) => {
    e.stopPropagation();
    stepPreviewGallery(1);
  });

  if (els.previewBody) {
    let lastImgTap = 0;
    let pvStartX = 0;
    let pvStartY = 0;

    els.previewBody.addEventListener('dblclick', (e) => {
      if (e.target && e.target.tagName === 'IMG') {
        togglePreviewImageZoom();
      }
    });

    els.previewBody.addEventListener('touchstart', (e) => {
      if (e.touches.length !== 1) return;
      pvStartX = e.touches[0].clientX;
      pvStartY = e.touches[0].clientY;
    }, { passive: true });

    els.previewBody.addEventListener('touchend', (e) => {
      if (!e.changedTouches.length) return;
      const dx = e.changedTouches[0].clientX - pvStartX;
      const dy = e.changedTouches[0].clientY - pvStartY;

      // Swipe left/right to flip gallery when not zoomed
      if (!state.previewZoomed && state.previewGallery.length > 1 && Math.abs(dx) > 54 && Math.abs(dx) > Math.abs(dy) * 1.4) {
        stepPreviewGallery(dx < 0 ? 1 : -1);
        return;
      }

      // Double-tap on image to zoom 2x
      if (Math.abs(dx) < 12 && Math.abs(dy) < 12 && e.target && e.target.tagName === 'IMG') {
        const now = Date.now();
        if (now - lastImgTap < 300) {
          togglePreviewImageZoom();
          lastImgTap = 0;
        } else {
          lastImgTap = now;
        }
      }
    }, { passive: true });
  }

  // Real Drag-to-Dismiss on Bottom Sheets (#folderModal & #shortcutModal)
  function attachSheetDragToDismiss(modalEl, sheetEl, scrollEl) {
    if (!modalEl || !sheetEl) return;
    let shStartY = 0;
    let shDragging = false;
    let shDy = 0;

    sheetEl.addEventListener('touchstart', (e) => {
      if (e.touches.length !== 1) return;
      const inScrolledList = scrollEl && scrollEl.contains(e.target) && scrollEl.scrollTop > 0;
      if (inScrolledList) return;
      shStartY = e.touches[0].clientY;
      shDragging = true;
      shDy = 0;
      sheetEl.style.transition = 'none';
    }, { passive: true });

    sheetEl.addEventListener('touchmove', (e) => {
      if (!shDragging || e.touches.length !== 1) return;
      const dy = e.touches[0].clientY - shStartY;
      if (dy > 0) {
        shDy = dy;
        sheetEl.style.transform = `translate3d(0, ${dy}px, 0)`;
        modalEl.style.background = `rgba(0, 0, 0, ${Math.max(0.08, 0.48 * (1 - dy / 340))})`;
      }
    }, { passive: true });

    sheetEl.addEventListener('touchend', () => {
      if (!shDragging) return;
      shDragging = false;
      sheetEl.style.transition = 'transform 0.22s cubic-bezier(0.22, 1, 0.36, 1)';
      if (shDy > 90) {
        sheetEl.style.transform = 'translate3d(0, 100%, 0)';
        setTimeout(() => {
          modalEl.classList.add('hidden');
          sheetEl.style.transform = '';
          sheetEl.style.transition = '';
          modalEl.style.background = '';
        }, 180);
      } else {
        sheetEl.style.transform = '';
        modalEl.style.background = '';
      }
    }, { passive: true });
  }

  attachSheetDragToDismiss(els.folderModal, els.folderModalSheet, els.folderModalList);
  attachSheetDragToDismiss(els.shortcutModal, els.shortcutModalSheet, els.shortcutModal?.querySelector('.scroll-list'));

  els.shortcutsGuideBtn?.addEventListener('click', () => {
    hapticTap();
    updateShortcutUrls();
    els.shortcutModal?.classList.remove('hidden');
  });
  els.closeShortcutModalBtn?.addEventListener('click', () => els.shortcutModal?.classList.add('hidden'));
  els.shortcutModal?.addEventListener('click', (e) => {
    if (e.target === els.shortcutModal) els.shortcutModal.classList.add('hidden');
  });

  els.sendOptionsToggleBtn?.addEventListener('click', () => {
    const expanded = els.sendOptionsToggleBtn.getAttribute('aria-expanded') === 'true';
    els.sendOptionsToggleBtn.setAttribute('aria-expanded', expanded ? 'false' : 'true');
    els.sendOptionsDrawer?.classList.toggle('hidden', expanded);
    hapticTap(5);
  });

  // Global Keyboard Shortcuts (Esc closes modals, Left/Right navigates preview gallery)
  document.addEventListener('keydown', (e) => {
    if (!els.previewModal.classList.contains('hidden')) {
      if (e.key === 'Escape') { closePreviewModal(); return; }
      if (e.key === 'ArrowLeft') { stepPreviewGallery(-1); return; }
      if (e.key === 'ArrowRight') { stepPreviewGallery(1); return; }
    } else if (!els.folderModal.classList.contains('hidden')) {
      if (e.key === 'Escape') { els.folderModal.classList.add('hidden'); return; }
    } else if (els.shortcutModal && !els.shortcutModal.classList.contains('hidden')) {
      if (e.key === 'Escape') { els.shortcutModal.classList.add('hidden'); return; }
    }
  });

  // Global Paste Anywhere (paste screenshot/files directly without opening Clipboard tab)
  document.addEventListener('paste', (e) => {
    if (!state.authenticated && state.requirePin) return;
    if (isAnyModalOpen()) return;
    const active = document.activeElement;
    if (active && (active.tagName === 'INPUT' || active.tagName === 'TEXTAREA' || active.isContentEditable)) {
      return;
    }
    const items = Array.from(e.clipboardData?.items || []);
    const files = [];
    for (const ci of items) {
      if (ci.kind === 'file') {
        const f = ci.getAsFile();
        if (f) files.push(f);
      }
    }
    if (files.length > 0) {
      e.preventDefault();
      if (files.length === 1 && files[0].type.startsWith('image/') && state.activeTab === 'text') {
        sendClipboardImageBlob(files[0], files[0].name || '');
      } else {
        switchTab('send');
        enqueueFiles(files);
      }
    }
  });

  els.pickMediaBtn.addEventListener('click', () => els.mediaInput.click());
  els.pickFilesBtn.addEventListener('click', () => els.fileInput.click());
  els.pickFolderBtn?.addEventListener('click', () => els.folderInput?.click());

  els.mediaInput.addEventListener('change', (e) => {
    enqueueFiles(e.target.files);
    e.target.value = '';
  });

  els.fileInput.addEventListener('change', (e) => {
    enqueueFiles(e.target.files);
    e.target.value = '';
  });

  els.folderInput?.addEventListener('change', (e) => {
    enqueueFiles(e.target.files);
    e.target.value = '';
  });

  els.skipDupToggle?.addEventListener('change', () => {
    state.skipDuplicates = !!els.skipDupToggle.checked;
    localStorage.setItem(STORAGE_SKIP_DUP_KEY, state.skipDuplicates ? '1' : '0');
    updateBackupBadgeUi();
    showToast(state.skipDuplicates ? t('toastSkipOn') : t('toastSkipOff'));
  });

  els.verifyHashToggle?.addEventListener('change', () => {
    state.verifySha256 = !!els.verifyHashToggle.checked;
    localStorage.setItem(STORAGE_VERIFY_HASH_KEY, state.verifySha256 ? '1' : '0');
    updateBackupBadgeUi();
    showToast(state.verifySha256 ? t('toastHashOn') : t('toastHashOff'));
  });

  els.receivedSearchInput?.addEventListener('input', () => {
    state.receivedSearchQuery = els.receivedSearchInput.value || '';
    els.receivedSearchClearBtn?.classList.toggle('hidden', !state.receivedSearchQuery.trim());
    renderReceivedFiles();
  });

  els.receivedSearchClearBtn?.addEventListener('click', () => {
    if (els.receivedSearchInput) els.receivedSearchInput.value = '';
    state.receivedSearchQuery = '';
    els.receivedSearchClearBtn.classList.add('hidden');
    renderReceivedFiles();
    els.receivedSearchInput?.focus();
  });

  const topbarEl = document.querySelector('.topbar');
  if (topbarEl) {
    const syncTopbarScroll = () => topbarEl.classList.toggle('scrolled', window.scrollY > 8);
    window.addEventListener('scroll', syncTopbarScroll, { passive: true });
    syncTopbarScroll();
  }

  els.resetBackupBtn?.addEventListener('click', async () => {
    state.localBackupMap = {};
    state.serverBackupCount = 0;
    saveLocalBackupMap();
    try {
      await apiFetch('/api/backup/index', { method: 'DELETE' });
    } catch {}
    updateBackupBadgeUi();
    showToast(t('toastBackupReset'));
  });

  els.quickCopyActionBtn?.addEventListener('click', () => {
    if (state.quickCopyContent) {
      copyToClipboard(state.quickCopyContent, els.quickCopyActionBtn);
      setTimeout(() => els.quickCopyBanner?.classList.add('hidden'), 600);
    }
  });

  els.quickCopyDismissBtn?.addEventListener('click', () => {
    els.quickCopyBanner?.classList.add('hidden');
  });

  els.libViewBtn?.addEventListener('click', () => {
    state.libViewMode = state.libViewMode === 'grid' ? 'list' : 'grid';
    const curRoot = state.libraryRoots.find((r) => r.id === state.libActiveRootId);
    renderLibraryView(curRoot?.name || t('libraryDefaultName'));
  });

  els.libraryRootPills?.addEventListener('click', (e) => {
    const btn = e.target.closest('[data-lib-root]');
    if (!btn) return;
    if (els.librarySearchInput) els.librarySearchInput.value = '';
    browseLibrary(btn.dataset.libRoot, '', '');
  });

  els.libraryBreadcrumbs?.addEventListener('click', (e) => {
    const btn = e.target.closest('[data-lib-crumb]');
    if (!btn || btn.classList.contains('current')) return;
    if (els.librarySearchInput) els.librarySearchInput.value = '';
    browseLibrary(state.libActiveRootId, btn.dataset.libCrumb || '', '');
  });

  els.librarySearchInput?.addEventListener('input', () => {
    clearTimeout(state.libSearchTimer);
    const val = els.librarySearchInput.value;
    els.librarySearchClearBtn?.classList.toggle('hidden', !val.trim());
    state.libSearchTimer = setTimeout(() => {
      browseLibrary(state.libActiveRootId, state.libCurrentPath, val);
    }, 260);
  });

  els.librarySearchClearBtn?.addEventListener('click', () => {
    if (els.librarySearchInput) els.librarySearchInput.value = '';
    els.librarySearchClearBtn.classList.add('hidden');
    browseLibrary(state.libActiveRootId, state.libCurrentPath, '');
  });

  els.libraryEntryList?.addEventListener('click', (e) => {
    const dirBtn = e.target.closest('[data-lib-open-dir]');
    if (dirBtn) {
      if (els.librarySearchInput) els.librarySearchInput.value = '';
      browseLibrary(state.libActiveRootId, dirBtn.dataset.libOpenDir || '', '');
      return;
    }
    const prevBtn = e.target.closest('[data-lib-preview-idx]');
    if (prevBtn) {
      const idx = Number(prevBtn.dataset.libPreviewIdx);
      const targetEntry = state.libEntries[idx];
      if (!targetEntry) return;
      const gallery = [];
      let startIdx = 0;
      for (const entry of state.libEntries) {
        if (!entry.isDirectory && entry.canPreview) {
          if (entry === targetEntry) startIdx = gallery.length;
          gallery.push({
            name: entry.name,
            mimeType: entry.mimeType,
            inlineUrl: withTokenUrl(`/api/library/${encodeURIComponent(state.libActiveRootId)}/file?path=${encodeURIComponent(entry.relativePath)}&inline=1`),
            downloadUrl: withTokenUrl(`/api/library/${encodeURIComponent(state.libActiveRootId)}/file?path=${encodeURIComponent(entry.relativePath)}`),
          });
        }
      }
      openGalleryAt(gallery, startIdx);
    }
  });

  updateBackupBadgeUi();

  // Full-Window Drag & Drop Portal (works from any tab!)
  let globalDragDepth = 0;
  const hasFilePayload = (dt) => dt && Array.from(dt.types || []).includes('Files');

  window.addEventListener('dragenter', (e) => {
    if (!hasFilePayload(e.dataTransfer) || isAnyModalOpen()) return;
    e.preventDefault();
    globalDragDepth++;
    els.globalDropOverlay?.classList.remove('hidden');
    els.dropZone?.classList.add('drag-over');
  });

  window.addEventListener('dragover', (e) => {
    if (!hasFilePayload(e.dataTransfer)) return;
    e.preventDefault();
  });

  window.addEventListener('dragleave', (e) => {
    if (globalDragDepth <= 0) return;
    globalDragDepth--;
    if (globalDragDepth <= 0) {
      globalDragDepth = 0;
      els.globalDropOverlay?.classList.add('hidden');
      els.dropZone?.classList.remove('drag-over');
    }
  });

  window.addEventListener('drop', async (e) => {
    if (!hasFilePayload(e.dataTransfer)) return;
    e.preventDefault();
    globalDragDepth = 0;
    els.globalDropOverlay?.classList.add('hidden');
    els.dropZone?.classList.remove('drag-over');
    if (isAnyModalOpen()) return;
    const pairs = await extractDroppedFilePairs(e.dataTransfer);
    if (pairs.length > 0) {
      switchTab('send');
      enqueueFiles(null, pairs);
    }
  });

  els.pauseAllUploadsBtn?.addEventListener('click', pauseAllUploads);
  els.resumeAllUploadsBtn?.addEventListener('click', resumeAllUploads);
  els.retryFailedUploadsBtn?.addEventListener('click', retryFailedUploads);

  els.clearDoneUploadsBtn.addEventListener('click', () => {
    for (const u of state.uploads) {
      if (u.status === 'done' || u.status === 'cancelled') revokeUploadThumb(u);
    }
    state.uploads = state.uploads.filter((u) => u.status !== 'done' && u.status !== 'cancelled');
    renderUploadQueue();
  });

  els.uploadQueueList.addEventListener('click', (e) => {
    const cancelBtn = e.target.closest('[data-cancel-upload]');
    if (cancelBtn) { cancelUpload(cancelBtn.dataset.cancelUpload); return; }
    const pauseBtn = e.target.closest('[data-pause-upload]');
    if (pauseBtn) { pauseUpload(pauseBtn.dataset.pauseUpload); return; }
    const resumeBtn = e.target.closest('[data-resume-upload]');
    if (resumeBtn) resumeUpload(resumeBtn.dataset.resumeUpload);
  });

  els.gridViewBtn.addEventListener('click', () => {
    state.sharedViewMode = state.sharedViewMode === 'grid' ? 'list' : 'grid';
    renderSharedItems();
  });

  els.selectModeBtn.addEventListener('click', () => {
    state.selectMode = !state.selectMode;
    if (!state.selectMode) state.selectedIds.clear();
    renderSharedItems();
  });

  els.selectAllBtn.addEventListener('click', () => {
    if (state.selectedIds.size === state.sharedItems.length) {
      state.selectedIds.clear();
    } else {
      state.sharedItems.forEach((i) => state.selectedIds.add(i.id));
    }
    renderSharedItems();
  });

  els.sharedList.addEventListener('click', (e) => {
    const selectTarget = e.target.closest('[data-toggle-select]');
    if (state.selectMode && selectTarget) {
      const id = selectTarget.dataset.toggleSelect;
      if (state.selectedIds.has(id)) state.selectedIds.delete(id);
      else state.selectedIds.add(id);
      renderSharedItems();
      return;
    }
    const folderBtn = e.target.closest('[data-open-folder]');
    if (folderBtn) { openFolderModal(folderBtn.dataset.openFolder); return; }
    const previewBtn = e.target.closest('[data-preview-id]');
    if (previewBtn) openPreviewModal(previewBtn.dataset.previewId);
  });

  els.textList.addEventListener('click', async (e) => {
    const copyBtn = e.target.closest('[data-copy-text-id]');
    if (copyBtn) {
      const msg = state.textMessages.find((m) => m.id === copyBtn.dataset.copyTextId);
      if (msg) copyToClipboard(msg.content, copyBtn);
      return;
    }
    const delBtn = e.target.closest('[data-delete-text-id]');
    if (delBtn) {
      try {
        await apiFetch(`/api/text/${encodeURIComponent(delBtn.dataset.deleteTextId)}`, { method: 'DELETE' });
        refreshState();
      } catch {
        showToast(t('toastDeleteFail'), 'error');
      }
      return;
    }
    // One-tap anywhere on clipboard message text (except hyperlinks or active selection) copies instantly
    const tapBody = e.target.closest('[data-tap-copy-id]');
    if (tapBody && !e.target.closest('a') && !(window.getSelection && window.getSelection().toString())) {
      const msg = state.textMessages.find((m) => m.id === tapBody.dataset.tapCopyId);
      if (msg) copyToClipboard(msg.content);
    }
  });

  // Auto-expanding clipboard textarea + live character counter + clear button
  function syncTextInputUi() {
    if (!els.textInput) return;
    els.textInput.style.height = 'auto';
    els.textInput.style.height = `${Math.min(200, Math.max(78, els.textInput.scrollHeight))}px`;
    const len = els.textInput.value.length;
    if (els.textMetaRow) els.textMetaRow.classList.toggle('hidden', len === 0);
    if (els.textCharCount) els.textCharCount.textContent = t('charCountFmt', len);
  }

  els.textInput?.addEventListener('input', syncTextInputUi);
  els.clearTextInputBtn?.addEventListener('click', () => {
    if (els.textInput) els.textInput.value = '';
    syncTextInputUi();
    els.textInput?.focus();
  });

  document.querySelectorAll('[data-copy-target]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const targetEl = document.getElementById(btn.dataset.copyTarget);
      if (targetEl) copyToClipboard(targetEl.textContent.trim(), btn);
    });
  });

  els.pasteBtn.addEventListener('click', async () => {
    if (navigator.clipboard?.readText) {
      try {
        const text = await navigator.clipboard.readText();
        if (text) {
          els.textInput.value = text;
          syncTextInputUi();
          return;
        }
      } catch {}
    }
    els.textInput.focus();
    showToast(t('toastPasteHint'));
  });

  // Paste image directly into textarea or anywhere on clipboard tab
  els.textInput.addEventListener('paste', (e) => {
    const items = e.clipboardData?.items;
    if (!items) return;
    for (const ci of items) {
      if (ci.type && ci.type.startsWith('image/')) {
        const blob = ci.getAsFile();
        if (blob) {
          e.preventDefault();
          sendClipboardImageBlob(blob, blob.name || '');
          return;
        }
      }
    }
  });

  els.sendClipImgBtn.addEventListener('click', async () => {
    // Try Clipboard API image read first (HTTPS/supported browsers), fallback to native iOS image picker
    if (navigator.clipboard?.read && window.isSecureContext) {
      try {
        const clipItems = await navigator.clipboard.read();
        for (const ci of clipItems) {
          const imgType = ci.types.find((t) => t.startsWith('image/'));
          if (imgType) {
            const blob = await ci.getType(imgType);
            await sendClipboardImageBlob(blob);
            return;
          }
        }
      } catch {}
    }
    els.clipImageInput.click();
  });

  els.clipImageInput.addEventListener('change', (e) => {
    const file = e.target.files?.[0];
    if (file) sendClipboardImageBlob(file, file.name);
    e.target.value = '';
  });

  async function sendText() {
    const content = els.textInput.value.trim();
    if (!content) {
      showToast(t('toastEnterText'));
      return;
    }
    els.sendTextBtn.disabled = true;
    try {
      const res = await apiFetch('/api/text', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ content }),
      });
      if (!res.ok) throw new Error();
      els.textInput.value = '';
      syncTextInputUi();
      showToast(t('toastTextSent'), 'success');
      await refreshState();
    } catch {
      showToast(t('toastTextFail'), 'error');
    } finally {
      els.sendTextBtn.disabled = false;
    }
  }

  els.sendTextBtn.addEventListener('click', sendText);
  els.textInput.addEventListener('keydown', (e) => {
    if ((e.metaKey || e.ctrlKey) && e.key === 'Enter') sendText();
  });

  els.pinSubmitBtn.addEventListener('click', submitPin);
  els.pinInput.addEventListener('input', () => {
    els.pinInput.value = els.pinInput.value.replace(/\D/g, '').slice(0, 6);
    if (els.pinInput.value.length === 6) submitPin();
  });
  els.pinInput.addEventListener('keydown', (e) => {
    if (e.key === 'Enter') submitPin();
  });

  els.closeFolderModalBtn.addEventListener('click', () => els.folderModal.classList.add('hidden'));
  els.folderModal.addEventListener('click', (e) => {
    if (e.target === els.folderModal) els.folderModal.classList.add('hidden');
  });

  els.closePreviewModalBtn.addEventListener('click', closePreviewModal);
  els.previewModal.addEventListener('click', (e) => {
    if (e.target === els.previewModal) closePreviewModal();
  });

  function autoRecoverInterruptedUploads() {
    let recovered = 0;
    for (const u of state.uploads) {
      if (u.status === 'error' && u.autoRecoverable) {
        u.status = 'queued';
        u.error = '';
        u.autoRecoverable = false;
        recovered++;
      }
    }
    if (recovered > 0) {
      renderUploadQueue();
      scheduleUploadWorkers();
    }
  }

  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'visible') {
      if (state.isQueueRunning) acquireWakeLock();
      if (state.authenticated && !state.kickedByHost) {
        autoRecoverInterruptedUploads();
        if (!state.isQueueRunning) refreshState();
        connectWebSocket();
      }
    }
  });

  window.addEventListener('online', () => {
    if (state.authenticated && !state.kickedByHost) {
      autoRecoverInterruptedUploads();
      connectWebSocket();
    }
  });

  bootstrap();
})();
