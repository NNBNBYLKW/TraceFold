using System.Xml.Linq;
using TraceFold.Media.Desktop.Localization;

namespace TraceFold.Media.Desktop.Tests.Support;

internal static class UiStringTestData
{
    public static InMemoryUiStringProvider FromResources(
        string language,
        params string[] keys)
    {
        string relativePath = Path.Combine(
            "apps",
            "media-desktop",
            "src",
            "TraceFold.Media.Desktop",
            "Strings",
            language,
            "Resources.resw");
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            string candidate = Path.Combine(current.FullName, relativePath);
            if (File.Exists(candidate))
            {
                Dictionary<string, string> resources = XDocument.Load(candidate)
                    .Root!
                    .Elements("data")
                    .Where(item => item.Attribute("name")?.Value is not null)
                    .ToDictionary(
                        item => item.Attribute("name")!.Value,
                        item => item.Element("value")?.Value ?? string.Empty,
                        StringComparer.Ordinal);
                if (keys.Length == 0)
                {
                    return new InMemoryUiStringProvider(resources);
                }

                return new InMemoryUiStringProvider(
                    keys.Distinct(StringComparer.Ordinal).ToDictionary(
                        key => key,
                        key => resources.TryGetValue(key, out string? value)
                            ? value!
                            : throw new KeyNotFoundException(
                                $"Missing {language} resource: {key}"),
                        StringComparer.Ordinal));
            }

            current = current.Parent;
        }

        throw new FileNotFoundException(
            $"UI resources are missing: {relativePath}");
    }

    public static InMemoryUiStringProvider MetadataEditor() =>
        new(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [UiTextKey.MetadataEditorMissingDocument] =
                "未找到可编辑的资料记录。",
            [UiTextKey.MetadataEditorVersionConflict] =
                "资料已在其他位置更新，请重新确认。",
            [UiTextKey.MetadataEditorSaveFailed] =
                "资料保存失败，请重试。"
        });

    public static InMemoryUiStringProvider Library() =>
        new(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [UiTextKey.LibraryMediaKindImage] = "图片",
            [UiTextKey.LibraryMediaKindVideo] = "视频",
            [UiTextKey.LibraryMediaKindComic] = "漫画",
            [UiTextKey.LibraryMediaKindAudio] = "音频",
            [UiTextKey.LibraryMediaKindSoftware] = "软件",
            [UiTextKey.LibraryMediaKindEBook] = "电子书",
            [UiTextKey.LibraryMediaKindUnknown] = "未知类型",
            [UiTextKey.LibraryFavoriteUnavailableAction] = "收藏不可用",
            [UiTextKey.SearchPrompt] =
                "输入内容后按 Enter 或选择“搜索”。",
            [UiTextKey.SearchCompletedFormat] =
                "已显示“{0}”在当前空间中的可列出结果。",
            [UiTextKey.SearchSubmittedScopeNames] =
                "搜索范围：文件名和显示名",
            [UiTextKey.SearchSubmittedScopeMusicTags] =
                "搜索范围：名称和音乐标签",
            [UiTextKey.SearchResultMusicTitleFormat] =
                "歌曲标题：{0}",
            [UiTextKey.SearchScopedUnsupported] =
                "此搜索入口不支持音乐标签范围；未显示或切换为标签搜索结果。",
            [UiTextKey.SearchPartiallyFailed] =
                "部分结果分组搜索失败；成功分组的结果仍可查看。",
            [UiTextKey.SearchFailed] = "搜索失败，请稍后重试。",
            [UiTextKey.SearchTextTooLong] =
                "搜索内容过长，请缩短后重试。",
            [UiTextKey.SearchTextInvalid] =
                "搜索内容包含不可用字符。",
            [UiTextKey.SearchGroupLibraryTitle] =
                "正式文件库（当前可列出项目）",
            [UiTextKey.SearchGroupLibraryDescription] =
                "当前正式文件库列出的项目；这不表示文件当前可访问。",
            [UiTextKey.SearchGroupInboxTitle] = "待入库",
            [UiTextKey.SearchGroupInboxDescription] =
                "当前空间的待入库项目。",
            [UiTextKey.SearchGroupAuthorsTitle] = "作者",
            [UiTextKey.SearchGroupAuthorsDescription] =
                "当前空间的作者词条。",
            [UiTextKey.SearchGroupSeriesTitle] = "系列",
            [UiTextKey.SearchGroupSeriesDescription] =
                "当前空间的系列词条。",
            [UiTextKey.SearchGroupTagsTitle] = "内容标签",
            [UiTextKey.SearchGroupTagsDescription] =
                "当前空间的内容标签。",
            [UiTextKey.SearchGroupUnknownTitle] = "未知结果分组",
            [UiTextKey.SearchGroupUnknownDescription] =
                "无法识别此结果分组。",
            [UiTextKey.SearchGroupNoMatches] = "没有匹配项。",
            [UiTextKey.SearchGroupFailedFormat] =
                "此分组搜索失败（{0}）。",
            [UiTextKey.SearchGroupHasMore] =
                "仅显示前一部分结果。打开对应页面查看更多。",
            [UiTextKey.SearchLibraryItemDetailFormat] =
                "{0} · 列表状态：{1}",
            [UiTextKey.SearchInboxItemDetailFormat] =
                "媒体：{0} · 待入库状态：{1}",
            [UiTextKey.SearchLibraryActualFileFormat] = "实际文件：{0}",
            [UiTextKey.SearchLibraryActualNameFormat] = "实际名称：{0}",
            [UiTextKey.SearchLibraryActualFolderFormat] = "实际目录：{0}",
            [UiTextKey.SearchLibrarySoftwarePackageFormat] =
                "软件包：{0}",
            [UiTextKey.SearchInboxActualNameFormat] = "实际名称：{0}",
            [UiTextKey.SearchActualNameNotRecorded] = "未记录实际名称",
            [UiTextKey.SearchResultActionLibrary] =
                "操作：在正式文件库中定位",
            [UiTextKey.SearchResultActionInbox] =
                "操作：在待入库项目中定位",
            [UiTextKey.SearchResultActionTaxonomy] =
                "操作：在词表中定位",
            [UiTextKey.SearchResultActionViewLibraryFiles] =
                "查看关联文件",
            [UiTextKey.SearchResultRelatedFilesAccessibleNameFormat] =
                "查看与{0}“{1}”关联的正式库文件",
            [UiTextKey.InboxStatusQueued] = "已排队",
            [UiTextKey.InboxStatusWaitingForStability] = "等待文件稳定",
            [UiTextKey.InboxStatusAnalyzing] = "正在分析",
            [UiTextKey.InboxStatusReadyToIngest] = "可以入库",
            [UiTextKey.InboxStatusRequiresProcessing] = "需要预处理",
            [UiTextKey.InboxStatusIngesting] = "正在入库",
            [UiTextKey.InboxStatusConflictBlocked] = "存在冲突",
            [UiTextKey.InboxStatusCleanupPending] = "等待清理",
            [UiTextKey.InboxStatusCompleted] = "已完成",
            [UiTextKey.InboxStatusRecoveryBlocked] = "恢复受阻",
            [UiTextKey.InboxStatusUnknown] = "状态未知",
            [UiTextKey.InboxStatusProcessing] = "正在处理",
            [UiTextKey.InboxStatusInterrupted] = "已中断",
            [UiTextKey.InboxStatusSourceMissing] = "源文件缺失",
            [UiTextKey.InboxStatusFailed] = "处理失败",
            [UiTextKey.TaxonomyKindAuthor] = "作者",
            [UiTextKey.TaxonomyKindSeries] = "系列",
            [UiTextKey.TaxonomyKindTag] = "内容标签",
            [UiTextKey.SearchTaxonomyItemDetailFormat] =
                "词条类型：{0} · 引用数：{1}",
            [UiTextKey.SearchTaxonomyKindUnknown] = "未知词条类型",
            [UiTextKey.SearchNavigationMissing] =
                "该结果已不在当前列表中。",
            [UiTextKey.SearchNavigationFailed] = "无法打开所选结果。",
            [UiTextKey.SearchNavigationShuttingDown] =
                "TraceFold 正在关闭，未打开该结果。",
            [UiTextKey.SearchNavigationMetadataFailed] =
                "未保存的资料未能写入，已停止导航。",
            [UiTextKey.SearchHostChanged] =
                "当前空间的连接状态已变化，请确认空间后重新搜索。",
            [UiTextKey.SearchUnavailableBeforeReady] =
                "当前空间准备完成后才能搜索。",
            [UiTextKey.SearchResultAccessibleNameSeparator] = "，",
            [UiTextKey.LibraryAvailabilityAvailable] = "可用",
            [UiTextKey.LibraryAvailabilityConfirmedMissing] = "文件缺失",
            [UiTextKey.LibraryAvailabilityRootMissing] = "文件库目录不可用",
            [UiTextKey.LibraryAvailabilityVolumeNotReady] = "磁盘未就绪",
            [UiTextKey.LibraryAvailabilityAccessDenied] = "无访问权限",
            [UiTextKey.LibraryAvailabilityIoUnavailable] = "暂时无法检查",
            [UiTextKey.LibraryAvailabilityInvalidPath] = "登记路径无效",
            [UiTextKey.LibraryAvailabilityUnknown] = "状态未知",
            [UiTextKey.LibraryLifecycleActive] = "使用中",
            [UiTextKey.LibraryLifecycleArchived] = "已归档",
            [UiTextKey.LibraryLifecycleRemoved] = "已移除",
            [UiTextKey.LibraryLifecycleUnknown] = "生命周期状态未知",
            [UiTextKey.LibraryCardAccessibleNameFormat] =
                "正式文件 {0}，实际文件 {1}，{2}",
            [UiTextKey.LibraryCardAccessibleWarningFormat] =
                "，访问状态 {0}",
            [UiTextKey.LibraryFilterMediaFormat] = "媒体：{0}",
            [UiTextKey.LibraryFilterAuthorFormat] = "作者：{0}",
            [UiTextKey.LibraryFilterSeriesFormat] = "系列：{0}",
            [UiTextKey.LibraryFilterTagFormat] = "标签：{0}",
            [UiTextKey.LibraryFilterLifecycleFormat] = "生命周期：{0}",
            [UiTextKey.LibraryFilterMissingAuthors] = "缺少作者",
            [UiTextKey.LibraryFilterMissingSeries] = "缺少系列",
            [UiTextKey.LibraryFilterMissingTags] = "缺少标签",
            [UiTextKey.LibraryFilterDisplayNameCustomized] =
                "显示名称：已自定义",
            [UiTextKey.LibraryFilterDisplayNameActual] =
                "显示名称：实际文件名",
            [UiTextKey.LibraryFilterReadingProgressInProgress] =
                "阅读进度：阅读中",
            [UiTextKey.LibraryFilterReadingProgressHasSavedPosition] =
                "阅读进度：有续读位置",
            [UiTextKey.ReadingProgressPageFormat] = "第 {0}/{1} 页",
            [UiTextKey.ReadingProgressChapterFormat] = "第 {0}/{1} 章",
            [UiTextKey.ReadingProgressKindComics] = "漫画",
            [UiTextKey.ReadingProgressKindEBooks] = "电子书",
            [UiTextKey.ReadingProgressComicEmpty] =
                "当前空间没有可继续阅读的漫画。",
            [UiTextKey.ReadingProgressEBookEmpty] =
                "当前空间没有可继续阅读的电子书。",
            [UiTextKey.ReadingProgressPdfKind] = "PDF 文档",
            [UiTextKey.ReadingProgressEpubKind] = "EPUB 电子书",
            [UiTextKey.LibraryFilterSearchScopeMusicTags] =
                "搜索范围：名称和音乐标签",
            [UiTextKey.LibraryRefreshCompleted] = "正式文件库已刷新。",
            [UiTextKey.LibraryPageNoChange] =
                "正式文件库页面内容无变化。",
            [UiTextKey.LibraryRefreshFailedFormat] =
                "刷新正式文件库失败：{0}",
            [UiTextKey.LibraryLoadMoreFailedFormat] =
                "加载当前列表更多记录失败：{0}",
            [UiTextKey.LibraryFilterAppliedRefreshFailed] =
                "筛选已应用，但正式文件库刷新失败，请重试刷新。",
            [UiTextKey.LibraryFilterAppliedRefreshIncomplete] =
                "筛选已应用，但正式文件库刷新尚未完成。",
            [UiTextKey.LibrarySortSaveFailedFormat] =
                "保存排序设置失败：{0}",
            [UiTextKey.LibraryAssetMissing] = "该正式资产已不存在。",
            [UiTextKey.LibraryAssetRevealUnavailable] =
                "正式文件已不在登记位置。",
            [UiTextKey.LibraryLifecycleBindingUnknown] =
                "该条目的生命周期状态或版本未经验证，因此未打开任何内容。",
            [UiTextKey.LibraryLifecycleBindingChanged] =
                "该条目已变化，请刷新列表后重试。",
            [UiTextKey.LibraryMetadataOnlyReadOnly] =
                "已归档和已移除条目仅显示资料；预览、播放、编辑和打开所在目录均已禁用。",
            [UiTextKey.LibraryArchiveDialogTitle] = "归档条目",
            [UiTextKey.LibraryArchiveDialogWarning] =
                "归档会将条目移出“使用中”列表；磁盘文件、资料和路径预留都会保留，之后可以恢复。",
            [UiTextKey.LibraryArchiveDialogPrimary] = "归档",
            [UiTextKey.LibraryRemoveDialogTitle] = "从文件库移除条目",
            [UiTextKey.LibraryRemoveDialogWarning] =
                "这是逻辑移除，不会删除磁盘文件，并保留资料和路径预留；之后可以恢复。",
            [UiTextKey.LibraryRemoveDialogPrimary] = "从文件库移除",
            [UiTextKey.LibraryRestoreDialogTitle] = "恢复条目",
            [UiTextKey.LibraryRestoreDialogWarning] =
                "恢复会将条目放回“使用中”文件库，不修改磁盘文件或现有资料。",
            [UiTextKey.LibraryRestoreDialogPrimary] = "恢复",
            [UiTextKey.LibraryLifecycleActionCancelledFormat] =
                "{0}已取消。",
            [UiTextKey.LibraryLifecycleActionBlockedFormat] =
                "{0}未提交（{1}）。",
            [UiTextKey.LibraryLifecycleActionFailedFormat] =
                "{0}失败（{1}）。",
            [UiTextKey.LibraryLifecycleActionFailed] = "{0}失败。",
            [UiTextKey.LibraryLifecycleActionCommittedFormat] =
                "{0}已完成。",
            [UiTextKey.LibraryLifecycleActionCommittedWithWarningFormat] =
                "{0}已完成，但清理报告了 {1}。",
            [UiTextKey.LibraryLifecycleActionCommittedRefreshCancelledFormat] =
                "{0}已完成，但列表刷新已取消。",
            [UiTextKey.LibraryLifecycleActionCommittedRefreshFailedFormat] =
                "{0}已完成，但列表刷新失败。",
            [UiTextKey.LibraryLifecycleActionCommittedRefreshCancelledWithWarningsFormat] =
                "{0}已完成，但列表刷新已取消。持续警告：{1}。",
            [UiTextKey.LibraryLifecycleActionCommittedRefreshFailedWithWarningsFormat] =
                "{0}已完成，但列表刷新失败。持续警告：{1}。",
            [UiTextKey.LibraryRestoreSelected] = "恢复",
            [UiTextKey.LibraryRestoreCancelled] = "恢复已取消。",
            [UiTextKey.LibraryRestoreCommitted] =
                "该条目已恢复为使用中。",
            [UiTextKey.LibraryRestoreCommittedWithWarningFormat] =
                "该条目已恢复为使用中，但清理报告了 {0}。",
            [UiTextKey.LibraryRestoreCommittedRefreshCancelled] =
                "该条目已恢复为使用中，但列表刷新已取消。",
            [UiTextKey.LibraryRestoreCommittedRefreshFailed] =
                "该条目已恢复为使用中，但列表刷新失败。",
            [UiTextKey.LibraryRestoreBlockedFormat] =
                "恢复未提交（{0}）。",
            [UiTextKey.LibraryRestoreFailedFormat] =
                "恢复失败（{0}）。",
            [UiTextKey.LibraryRestoreFailed] = "恢复失败。",
            [UiTextKey.LibraryMissingRemoved] =
                "失效记录已移除；磁盘文件未被删除。",
            [UiTextKey.LibraryMissingRemovedRefreshCancelled] =
                "失效记录已移除，列表刷新已取消。",
            [UiTextKey.LibraryMissingRemovalCancelled] =
                "移除失效记录已取消。",
            [UiTextKey.LibraryMissingRemovedRefreshFailed] =
                "失效记录已移除，但列表刷新失败。",
            [UiTextKey.LibraryMissingRemovalFailed] =
                "无法移除失效记录。",
            [UiTextKey.LibraryBatchUpdatedFormat] =
                "已批量修改 {0} 项正式文件。",
            [UiTextKey.LibraryBatchCancelled] =
                "批量修改已取消，当前选择已保留。",
            [UiTextKey.LibraryBatchOpenFailed] =
                "无法打开或提交批量编辑，当前选择已保留。",
            [UiTextKey.LibraryBatchUndoCompletedFormat] =
                "已撤销上一批修改，恢复 {0} 项。",
            [UiTextKey.LibraryBatchUndoCancelled] = "撤销已取消。",
            [UiTextKey.LibraryBatchUndoFailed] = "无法撤销上一批修改。",
            [UiTextKey.LibraryAutomaticRefreshFailedFormat] =
                "自动核对正式文件库失败：{0}",
            [UiTextKey.LibraryDetailsLoadFailedFormat] =
                "加载资产详情失败：{0}",
            [UiTextKey.LibraryQueryChangedSelectionCleared] =
                "查询条件已变化，已取消选择。",
            [UiTextKey.LibraryBatchErrorVersionConflict] =
                "选择中的资料已变化，请刷新后重试。",
            [UiTextKey.LibraryBatchErrorSelectionMissing] =
                "选择中的资料已不存在，请刷新后重试。",
            [UiTextKey.LibraryBatchErrorIncomplete] =
                "批量修改未完成，当前选择已保留。",
            [UiTextKey.LibraryMissingErrorRecordMissing] =
                "该记录已不存在，请刷新后重试。",
            [UiTextKey.LibraryMissingErrorReappeared] =
                "该文件已恢复或当前无法确认缺失，记录未移除。",
            [UiTextKey.LibraryMissingErrorChanged] =
                "该记录已变化，请刷新后重试。",
            [UiTextKey.LibraryMissingErrorRootChanged] =
                "正式文件库目录已变化，请刷新后重试。",
            [UiTextKey.LibraryMissingErrorPathChanged] =
                "该记录路径已变化，请刷新后重试。",
            [UiTextKey.LibraryMissingErrorBound] =
                "该记录仍有关联操作，当前无法安全移除。",
            [UiTextKey.LibraryMissingErrorPersistence] =
                "无法写入正式文件库数据库，记录未移除。",
            [UiTextKey.LibraryMissingErrorUnknown] =
                "无法移除失效记录，请刷新后重试。",
            [UiTextKey.LibraryUndoErrorVersionConflict] =
                "资料已在撤销后发生变化，无法撤销上一批修改。",
            [UiTextKey.LibraryUndoErrorUnavailable] =
                "当前没有可撤销的批量修改。",
            [UiTextKey.LibraryUndoErrorUnknown] = "无法撤销上一批修改。",
            [UiTextKey.LibrarySavedViewsActiveOnly] =
                "只有选择“使用中”文件库视图时才能保存或更新保存视图。",
            [UiTextKey.LibrarySavedViewsNameLabel] = "保存视图名称",
            [UiTextKey.LibrarySavedViewsNamePlaceholder] = "为此筛选命名",
            [UiTextKey.LibrarySavedViewsNameFilterLabel] =
                "按名称查找已保存筛选",
            [UiTextKey.LibrarySavedViewsNameFilterPlaceholder] =
                "输入已保存筛选名称中的一部分",
            [UiTextKey.LibrarySavedViewsClearNameFilter] = "清除名称查找",
            [UiTextKey.LibrarySavedViewsVisibleCount] =
                "当前显示的已保存筛选数量",
            [UiTextKey.LibrarySavedViewsVisibleCountFormat] =
                "当前显示 {0} · 共 {1}",
            [UiTextKey.LibrarySavedViewsNameFilterEmpty] =
                "当前名称查找与显示范围没有匹配。",
            [UiTextKey.LibrarySavedViewsUnavailable] =
                "此构建未启用已保存视图。",
            [UiTextKey.LibrarySavedViewsLoaded] = "已加载保存视图。",
            [UiTextKey.LibrarySavedViewsSavedFormat] =
                "已保存视图“{0}”。",
            [UiTextKey.LibrarySavedViewsDeletedFormat] =
                "已删除保存视图“{0}”。",
            [UiTextKey.LibrarySavedViewsAppliedFormat] =
                "已应用保存视图“{0}”。",
            [UiTextKey.LibrarySavedViewsBlocked] =
                "保存视图当前不能按原定义使用。",
            [UiTextKey.LibrarySavedViewsNotFound] =
                "保存视图已不存在。",
            [UiTextKey.LibrarySavedViewsVersionConflict] =
                "保存视图已变化，请刷新后重试。",
            [UiTextKey.LibrarySavedViewsInapplicableCountFormat] =
                "不可应用 {0} · 共 {1}",
            [UiTextKey.LibrarySavedViewsFailedFormat] =
                "保存视图操作失败（{0}）。",
            [UiTextKey.LibrarySavedViewsStateSupported] = "可用",
            [UiTextKey.LibrarySavedViewsStateUnknownDefinitionVersion] =
                "由较新版本创建",
            [UiTextKey.LibrarySavedViewsStateInvalidDefinition] =
                "保存的定义无效",
            [UiTextKey.LibrarySavedViewsStateMissingReferences] =
                "所需作者、系列或标签已缺失",
            [UiTextKey.LibrarySavedViewsStateReferenceValidationFailed] =
                "引用校验失败",
            [UiTextKey.LibrarySavedViewsInvalidAuthorFormat] =
                "缺失或类型错误的作者：{0}",
            [UiTextKey.LibrarySavedViewsInvalidSeriesFormat] =
                "缺失或类型错误的系列：{0}",
            [UiTextKey.LibrarySavedViewsInvalidTagFormat] =
                "缺失或类型错误的标签：{0}",
            [UiTextKey.LibrarySavedViewsInvalidReferenceAccessibleFormat] =
                "{0}。校验详情：{1}。",
            [UiTextKey.LibrarySavedViewsReferenceRepairHelp] =
                "当前空间只允许移除已确认缺失或类型不符的引用。",
            [UiTextKey.LibrarySavedViewsReferenceRepairConfirmTitle] =
                "移除失效引用",
            [UiTextKey.LibrarySavedViewsReferenceRepairConfirmFormat] =
                "要从保存视图“{0}”中移除“{1}”吗？",
            [UiTextKey.LibrarySavedViewsReferencesConfirmFormat] =
                "要从保存视图“{0}”中一次移除 {1} 项已确认失效的引用吗？\n\n{2}\n\n有效条件会保留并重新验证，视图不会被自动应用。",
            [UiTextKey.LibrarySavedViewsReferenceRepairConfirmPrimary] =
                "移除引用",
            [UiTextKey.LibrarySavedViewsReferenceRepairConfirmCancel] =
                "取消",
            [UiTextKey.LibrarySavedViewsReferenceRemovedFormat] =
                "已从保存视图“{1}”中移除{0}。",
            [UiTextKey.LibrarySavedViewsReferencesRemovedFormat] =
                "已从“{1}”移除 {0} 项失效引用。",
            [UiTextKey.LibrarySavedViewsCommittedRefreshFailedFormat] =
                "{0} 已保存筛选列表未能重新加载；请先使用“刷新”重试，再修复其他条目。",
            [UiTextKey.LibrarySavedViewsReferenceInspectionLoading] =
                "正在检查当前空间中的引用…",
            [UiTextKey.LibrarySavedViewsReferenceNoLongerInvalid] =
                "当前没有已确认失效的引用；未修改保存视图。",
            [UiTextKey.LibraryImportComicFolder] = "导入漫画文件夹",
            [UiTextKey.LibraryImportComicFolderPickerTitle] =
                "选择漫画图片文件夹",
            [UiTextKey.LibraryImportComicFolderReviewFormat] =
                "来源：{0}；页数 {1}；来源类型 {2}；大小 {3:N0} 字节；SHA-256 {4}。",
            [UiTextKey.LibraryImportComicFolderTargetFormat] =
                "目标名称：{0}。{1}",
            [UiTextKey.LibraryImportComicFolderTargetAvailable] =
                "目标可用，源文件夹会保留。",
            [UiTextKey.LibraryImportComicFolderTargetConflict] =
                "目标名称已存在。",
            [UiTextKey.LibraryImportComicFolderTargetLabel] =
                "目标文件夹名",
            [UiTextKey.LibraryImportComicFolderTargetRevalidate] =
                "导入时会重新检查该名称和可用性。",
            [UiTextKey.LibraryImportComicFolderConfirm] = "确认导入",
            [UiTextKey.LibraryImportComicFolderCancel] = "取消",
            [UiTextKey.LibraryImportComicFolderCancelled] =
                "已取消漫画文件夹导入。",
            [UiTextKey.LibraryImportComicFolderIdle] =
                "可以导入一个漫画文件夹。",
            [UiTextKey.LibraryImportComicFolderScanActive] =
                "待入库扫描正在进行，请等待完成。",
            [UiTextKey.LibraryImportComicFolderScanPending] =
                "待入库扫描已排队。",
            [UiTextKey.LibraryImportComicFolderBusy] =
                "漫画文件夹导入正在进行。",
            [UiTextKey.LibraryImportComicFolderQueued] =
                "漫画文件夹导入已排队。",
            [UiTextKey.LibraryImportComicFolderCompleted] =
                "漫画文件夹已作为单卷导入。",
            [UiTextKey.LibraryImportComicFolderCleanupPending] =
                "漫画文件夹已导入，但清理仍待完成。",
            [UiTextKey.LibraryImportComicFolderConflict] =
                "目标名称与现有资料冲突。",
            [UiTextKey.LibraryImportComicFolderPreviewExpired] =
                "导入预览已过期。",
            [UiTextKey.LibraryImportComicFolderSourceChanged] =
                "预览后源文件夹已变化。",
            [UiTextKey.LibraryImportComicFolderNotReady] =
                "当前空间尚未准备好。",
            [UiTextKey.LibraryImportComicFolderShuttingDown] =
                "应用正在关闭。",
            [UiTextKey.LibraryImportComicFolderFailed] =
                "漫画文件夹导入失败。",
            [UiTextKey.LibraryImportComicFolderErrorFormat] = "{0}（{1}）",
            [UiTextKey.LibraryImportComicFolderIdentityFormat] =
                "操作 {0}；资产 {1}；目标 {2}。",
            [UiTextKey.LibraryImportComicFolderNotAssigned] = "未分配",
            [UiTextKey.LibraryImportComicFolderRefreshFailedFormat] =
                "{0} 文件库刷新失败（{1}）。",
            [UiTextKey.LibraryImportComicFolderSourceKindDirectory] =
                "图片目录",
            [UiTextKey.LibraryImportComicFolderSourceKindCbz] =
                "CBZ 压缩包",
            [UiTextKey.LibraryImportComicFolderSourceKindUnknown] =
                "未知来源",
            [UiTextKey.AudioPlay] = "播放",
            [UiTextKey.AudioPause] = "暂停",
            [UiTextKey.AudioPrevious] = "上一首",
            [UiTextKey.AudioNext] = "下一首",
            [UiTextKey.AudioPlaySelected] = "播放所选音频",
            [UiTextKey.AudioPlayAlbum] = "播放专辑",
            [UiTextKey.AudioLibraryPlaySuperseded] =
                "所选音轨或播放队列已变化，本次未开始播放。请核对当前曲目后重试。",
            [UiTextKey.AudioPlayAlbumUnavailable] =
                "当前音轨缺少可信的专辑和专辑艺术家，已保留原播放队列。",
            [UiTextKey.AudioAppendAlbum] =
                "将专辑加入当前队列",
            [UiTextKey.AudioAppendAlbumAddedFormat] =
                "已将 {0} 首专辑音轨加入当前队列。",
            [UiTextKey.AudioAppendAlbumAlreadyQueued] =
                "所选专辑的全部音轨已在当前队列中。",
            [UiTextKey.AudioAppendAlbumUnavailable] =
                "所选专辑不完整或其身份已变化，已保留原播放队列。",
            [UiTextKey.AudioAppendAlbumQueueFull] =
                "整批专辑音轨会超过 512 首队列上限，因此未加入；原播放队列保持不变。",
            [UiTextKey.AudioAppendSelected] =
                "追加到当前队列",
            [UiTextKey.AudioAppendAddedFormat] =
                "已将 {0} 追加到当前队列。",
            [UiTextKey.AudioAppendAlreadyQueued] =
                "所选音轨已在当前队列中。",
            [UiTextKey.AudioBatchAppendAddedFormat] =
                "已将 {0} 首所选音频追加到当前队列；跳过 {1} 首已在队列中的重复条目。",
            [UiTextKey.AudioBatchAppendAddedToEmptyFormat] =
                "已将 {0} 首所选音频加入空队列；播放仍保持暂停，不会自动开始。",
            [UiTextKey.AudioBatchAppendAlreadyQueuedFormat] =
                "未新增条目；所选 {0} 首音频均已在当前队列中。",
            [UiTextKey.AudioBatchAppendQueueFull] =
                "所选音频在去除重复后仍会超过 512 首队列上限，因此未追加任何条目；原播放队列保持不变。",
            [UiTextKey.AudioBatchAppendUnavailable] =
                "仅可将当前未变更选择中的至少两首当前可用 Active 音频整批追加；播放队列未改变。",
            [UiTextKey.AudioBatchPlayNextPlacedFormat] =
                "已将所选音频紧接当前曲目排列：新增 {0} 首，移动 {1} 首；播放仍保持当前状态。",
            [UiTextKey.AudioBatchPlayNextAlreadyPlaced] =
                "所选音频已紧接当前曲目排列；队列未改变，播放仍保持当前状态。",
            [UiTextKey.AudioBatchPlayNextQueueFull] =
                "所选音频会超过 512 首队列上限，因此未移动或新增任何条目；原播放队列保持不变。",
            [UiTextKey.AudioBatchPlayNextAmbiguous] =
                "所选音频在当前队列中对应多个条目，无法确定移动对象；原播放队列保持不变。",
            [UiTextKey.AudioBatchPlayNextConflict] =
                "所选音频的队列条目身份发生冲突；原播放队列保持不变。",
            [UiTextKey.AudioBatchPlayNextUnavailable] =
                "仅当存在当前曲目且未开启随机播放或单曲循环时，才能把至少两首当前可用音频紧接当前曲目排列；原播放队列保持不变。",
            [UiTextKey.AudioBatchPlayNextFailed] =
                "无法把所选音频紧接当前曲目排列；原播放队列保持不变。",
            [UiTextKey.AudioPlayNextSelected] = "下一首播放",
            [UiTextKey.AudioInsertedNextFormat] =
                "已将 {0} 插到当前曲后。",
            [UiTextKey.AudioMovedNextFormat] =
                "已将 {0} 移到当前曲后。",
            [UiTextKey.AudioInsertNextNoChange] =
                "所选音轨已在当前曲或下一位。",
            [UiTextKey.AudioQueueEditSuperseded] =
                "所选音轨或播放队列已变化。本次未调整队列，请核对当前曲目后重试。",
            [UiTextKey.AudioInsertNextUnavailable] =
                "随机播放或单曲循环模式下不能指定下一首。",
            [UiTextKey.AudioInsertNextAmbiguous] =
                "所选音轨在当前队列中出现了多次。为保持原顺序，未调整队列；请先移除一个重复项，再选择下一首播放。",
            [UiTextKey.AudioQueueFull] =
                "播放队列已满，未插入所选音轨。",
            [UiTextKey.AudioQueueHeading] = "播放队列",
            [UiTextKey.AudioQueueHeadingCountFormat] =
                "播放队列 · {0} 首",
            [UiTextKey.AudioQueueHeadingPositionFormat] =
                "播放队列 · 第 {0}/{1} 首",
            [UiTextKey.AudioQueueItemDurationAccessibleFormat] =
                "时长 {0}",
            [UiTextKey.AudioQueueItemDurationUnknownAccessible] =
                "时长未知",
            [UiTextKey.AudioQueueKnownDurationFormat] =
                "总时长：{0}",
            [UiTextKey.AudioQueueKnownDurationPartialFormat] =
                "已知时长合计：{0}；另有 {1} 首时长未知。",
            [UiTextKey.AudioQueueDurationAllUnknownFormat] =
                "总时长未知；{0} 首都没有可用的时长信息。",
            [UiTextKey.AudioQueueEmpty] = "播放队列为空。",
            [UiTextKey.AudioClearQueueNotSaved] =
                "已清空本次会话中的播放队列，但未保存该更改。",
            [UiTextKey.AudioClearQueueConflict] =
                "已清空本次会话中的播放队列，但已保存的队列已在别处变化，因此未保存本次清空。",
            [UiTextKey.AudioUndoClearQueue] = "撤销清空",
            [UiTextKey.AudioClearQueueUndone] =
                "播放队列已恢复，当前保持暂停。",
            [UiTextKey.AudioClearQueueUndoUnavailable] =
                "播放队列或会话已经变化，无法再撤销这次清空。",
            [UiTextKey.AudioUndoRemoveQueueEntry] =
                "撤销移除",
            [UiTextKey.AudioQueueEntryRemovedFormat] =
                "已从播放队列移除 {0}。",
            [UiTextKey.AudioQueueEntryRemovalUnavailable] =
                "播放队列已经变化，或该条目已不在队列中，因此未执行移除。",
            [UiTextKey.AudioQueueEntryRemovalUndoneFormat] =
                "已将 {0} 恢复到原队列位置；未自动开始播放。",
            [UiTextKey.AudioQueueEntryRemovalUndoUnavailable] =
                "播放队列或会话已经变化，无法再撤销这次移除。",
            [UiTextKey.AudioLocateCurrentQueueItem] =
                "定位正在播放曲目",
            [UiTextKey.AudioCurrentQueueItemLocated] =
                "当前曲目已在播放队列中显示。",
            [UiTextKey.AudioQueueLocateLabel] =
                "在当前队列中查找曲目",
            [UiTextKey.AudioQueueLocatePlaceholder] =
                "曲名或艺人",
            [UiTextKey.AudioQueueLocateAction] =
                "在队列中查找",
            [UiTextKey.AudioQueueLocatePrompt] =
                "请重新查找，以定位当前队列中的匹配项。",
            [UiTextKey.AudioQueueSongTitleFormat] =
                "歌曲标题：{0}",
            [UiTextKey.AudioQueueLocateDescriptionFormat] =
                "{0}；{1}",
            [UiTextKey.AudioQueueLocateMetadataPending] =
                "正在载入当前队列的曲目资料；完成后会自动重新查找。",
            [UiTextKey.AudioQueueLocateMetadataUnavailable] =
                "部分队列条目的曲目资料仍不可用，无法可靠确认匹配项。",
            [UiTextKey.AudioQueueLocatePartialLoadingFormat] =
                "已显示 {0}/{1} 个可确认匹配；{2} 个队列条目正在载入，完成后会自动更新。",
            [UiTextKey.AudioQueueLocatePartialUnavailableFormat] =
                "已显示 {0}/{1} 个可确认匹配；{2} 个队列条目的资料不可用，结果可能不完整。",
            [UiTextKey.AudioQueueLocateEmpty] =
                "当前队列中没有符合该曲名或艺人的条目。",
            [UiTextKey.AudioQueueLocateFoundFormat] =
                "找到 {0} 个匹配的队列条目。",
            [UiTextKey.AudioQueueLocateLimitedFormat] =
                "仅显示前 {0} 个匹配的队列条目；可缩小查找范围。",
            [UiTextKey.AudioQueueLocateRangeFormat] =
                "已显示 {0}/{1} 个匹配的队列条目。",
            [UiTextKey.AudioQueueLocateShowMore] =
                "显示更多匹配",
            [UiTextKey.AudioQueueLocateFocusingFormat] =
                "正在队列中定位“{0}”；播放状态不变。",
            [UiTextKey.AudioQueueLocateFocusFailed] =
                "匹配结果仍在列表中，但无法聚焦对应的队列行。请滚动下方队列或重试。",
            [UiTextKey.AudioQueueLocateLocatedFormat] =
                "{0} 已在队列中显示；播放状态未改变。",
            [UiTextKey.AudioQueuePositionFormat] =
                "队列第 {0}/{1} 项",
            [UiTextKey.AudioQueueEntryIdFormat] =
                "条目 ID：{0}",
            [UiTextKey.AudioQueueLocateResultAccessibleFormat] =
                "{0}；{1}；{2}；条目 ID：{3}",
            [UiTextKey.AudioQueueLocateResultWithSongTitleAccessibleFormat] =
                "{0}；{1}；{2}；{3}；条目 ID：{4}",
            [UiTextKey.AudioQueueLocateSwitchToTrackAccessibleFormat] =
                "切到此曲：{0}，{1}",
            [UiTextKey.AudioShowCurrentTrackInLibrary] =
                "在正式库中显示",
            [UiTextKey.AudioShowCurrentTrackInLibraryAccessibleName] =
                "在正式文件库中显示当前播放曲目",
            [UiTextKey.AudioOpeningCurrentTrackInLibrary] =
                "正在正式文件库中打开当前曲目。",
            [UiTextKey.AudioCurrentTrackShownInLibrary] =
                "已在正式文件库中选中当前曲目，播放状态未改变。",
            [UiTextKey.AudioCurrentTrackLibraryUnavailable] =
                "当前曲目已不在本空间的正式文件库中，或当前不可用。",
            [UiTextKey.AudioCurrentTrackLibraryShuttingDown] =
                "TraceFold 正在关闭，未打开正式文件库。",
            [UiTextKey.AudioCurrentTrackLibraryFailed] =
                "无法在正式文件库中显示当前曲目。",
            [UiTextKey.AudioShowQueueEntryInLibrary] =
                "在正式库中显示",
            [UiTextKey.AudioShowQueueEntryInLibraryFormat] =
                "在正式文件库中显示 {0}；条目 {1}",
            [UiTextKey.AudioOpeningQueueEntryInLibrary] =
                "正在正式文件库中打开所选队列条目。",
            [UiTextKey.AudioQueueEntryShownInLibrary] =
                "已在正式文件库中选中该队列条目；当前曲目和播放状态未改变。",
            [UiTextKey.AudioQueueEntryLibraryUnavailable] =
                "所选队列条目已不在本空间的正式文件库中，或当前不可用。",
            [UiTextKey.AudioQueueEntryLibraryShuttingDown] =
                "TraceFold 正在关闭，未打开正式文件库。",
            [UiTextKey.AudioQueueEntryLibraryFailed] =
                "无法在正式文件库中显示所选队列条目。",
            [UiTextKey.AudioQueueEntryLibrarySuperseded] =
                "队列条目在正式文件库显示前已经变化。",
            [UiTextKey.AudioVolumeFormat] = "音量 {0:0}%",
            [UiTextKey.AudioVolumeMutedFormat] =
                "已静音 · 音量 {0:0}%",
            [UiTextKey.AudioMute] = "静音",
            [UiTextKey.AudioUnmute] = "取消静音",
            [UiTextKey.AudioVolumeChangeFailed] =
                "无法更改播放器音量。若实际状态无法确认，将保持静音。",
            [UiTextKey.AudioPlaybackRateAccessibleFormat] =
                "播放速度：{0}",
            [UiTextKey.AudioPlaybackRateMenuTitle] =
                "播放速度",
            [UiTextKey.AudioPlaybackRateHelpFormat] =
                "选择本窗口当前音频的播放速度 {0}；不会更改系统或其它窗口。",
            [UiTextKey.AudioPlaybackRateUnavailable] =
                "此版本无法更改音频播放速度。",
            [UiTextKey.AudioPlaybackRateUnsupported] =
                "此播放器不支持更改播放速度。",
            [UiTextKey.AudioPlaybackRateUnprepared] =
                "当前音频尚未准备或暂时无法控制，播放速度不可更改。",
            [UiTextKey.AudioPlaybackRateChangeFailed] =
                "无法应用所选播放速度；按钮继续显示播放器确认的实际速度。",
            [UiTextKey.AudioQueueLimitedFormat] =
                "播放队列显示 {1} 首可见音频中的 {0} 首（容量 {2}），并包含所选音频、优先其后曲目。",
            [UiTextKey.AudioMoveUp] = "上移",
            [UiTextKey.AudioMoveDown] = "下移",
            [UiTextKey.AudioRemove] = "从队列移除",
            [UiTextKey.AudioMoveUpFormat] = "上移 {0}",
            [UiTextKey.AudioMoveDownFormat] = "下移 {0}",
            [UiTextKey.AudioMoveToStartFormat] =
                "将 {0} 移到队首；条目 {1}",
            [UiTextKey.AudioMoveToEndFormat] =
                "将 {0} 移到队尾；条目 {1}",
            [UiTextKey.AudioQueueMovedToPositionFormat] =
                "已将 {0} 移到可见队列的第 {1} 首。",
            [UiTextKey.AudioQueueMovedToStartFormat] =
                "已将 {0} 移到当前可见队列的队首。",
            [UiTextKey.AudioQueueMovedToEndFormat] =
                "已将 {0} 移到当前可见队列的队尾。",
            [UiTextKey.AudioQueueAlreadyAtStart] =
                "该条目已在当前可见队列的队首。",
            [UiTextKey.AudioQueueAlreadyAtEnd] =
                "该条目已在当前可见队列的队尾。",
            [UiTextKey.AudioQueueMoveUnavailable] =
                "播放队列或会话已经变化，因此未移动该条目。",
            [UiTextKey.AudioQueueMoveShuffleNotice] =
                "当前随机播放顺序保持不变。",
            [UiTextKey.AudioRemoveFormat] = "从队列移除 {0}",
            [UiTextKey.AudioUnknownTrack] = "未知音频",
            [UiTextKey.AudioUnknownArtistAlbum] = "艺术家和专辑未知",
            [UiTextKey.AudioMetadataUnknown] = "未知",
            [UiTextKey.AudioStateUnknown] = "未知",
            [UiTextKey.AudioStateStopped] = "已停止",
            [UiTextKey.AudioStatePaused] = "已暂停",
            [UiTextKey.AudioStateBuffering] = "正在缓冲",
            [UiTextKey.AudioStatePlaying] = "正在播放",
            [UiTextKey.AudioStateEnded] = "已结束",
            [UiTextKey.AudioStateClosed] = "已关闭",
            [UiTextKey.AudioCodecUnavailable] = "此音频所需的编解码器不可用。",
            [UiTextKey.AudioUnsupported] = "不支持此音频格式。",
            [UiTextKey.AudioSourceUnavailable] = "音频源不可用。",
            [UiTextKey.AudioSourceChanged] = "音频源已变化，请刷新文件库后重试。",
            [UiTextKey.AudioRestoreUnmapped] =
                "此队列项来自未映射的恢复内容，当前空间不能播放；请移除该项后继续。",
            [UiTextKey.AudioReleaseUnknown] =
                "音频播放未确认完整释放，请关闭应用后重试。",
            [UiTextKey.AudioPlaybackFailed] = "音频播放失败。",
            [UiTextKey.AudioSeekUnavailable] = "请求的播放位置不可用。",
            [UiTextKey.AudioSeekBackward10Button] = "−10 秒",
            [UiTextKey.AudioSeekForward10Button] = "+10 秒",
            [UiTextKey.AudioSeekBackward10Label] = "后退 10 秒",
            [UiTextKey.AudioSeekForward10Label] = "前进 10 秒",
            [UiTextKey.AudioSeekRelativeUnavailable] =
                "当前音频尚未准备到可控制状态时不可用。",
            [UiTextKey.AudioSeekRelativeStateUnavailable] =
                "仅在当前曲目正在播放或暂停时可用。",
            [UiTextKey.AudioSeekRelativePositionUnavailable] =
                "实际播放位置和时长可用前不可用。",
            [UiTextKey.AudioSeekRelativeScrubActiveHelp] =
                "正在调整进度时不可用；完成或取消拖动后可重试。",
            [UiTextKey.AudioSeekBackward10Help] =
                "后退 10 秒，不改变播放或暂停状态。",
            [UiTextKey.AudioSeekForward10Help] =
                "前进 10 秒，不改变播放或暂停状态。",
            [UiTextKey.AudioSeekBackward10AtStartHelp] =
                "已位于音频开头时不可用。",
            [UiTextKey.AudioSeekForward10NearEndHelp] =
                "剩余不超过 10 秒时不可用；请使用进度滑条。",
            [UiTextKey.AudioPersistenceUnavailable] =
                "此空间不支持保存音频队列。",
            [UiTextKey.AudioPersistenceConflict] =
                "音频队列已在其他位置变化，请刷新后重试。",
            [UiTextKey.AudioPersistenceFailed] = "无法保存音频队列。",
            [UiTextKey.AudioProviderUnavailable] = "此版本暂不提供音频播放。",
            [UiTextKey.AudioOperationCancelled] = "音频操作已取消。",
            [UiTextKey.AudioOperationFailed] = "音频操作未完成。",
            [UiTextKey.AudioRepeatFormat] = "重复：{0}",
            [UiTextKey.AudioRepeatOff] = "关闭",
            [UiTextKey.AudioRepeatOne] = "单曲",
            [UiTextKey.AudioRepeatAll] = "全部",
            [UiTextKey.AudioShuffleOn] = "随机播放：开",
            [UiTextKey.AudioShuffleOff] = "随机播放：关",
            [UiTextKey.ComicReaderAcceptMapping] = "接受此页映射",
            [UiTextKey.ComicReaderBookmarkDeleted] = "漫画书签已删除。",
            [UiTextKey.ComicReaderBookmarkDeleteTitle] =
                "删除漫画书签？",
            [UiTextKey.ComicReaderBookmarkDeleteConfirmationFormat] =
                "要删除“{3}”中第 {1}/{2} 页的书签“{0}”吗？",
            [UiTextKey.ComicReaderBookmarkDeleteConfirm] =
                "删除书签",
            [UiTextKey.ComicReaderBookmarkDeleteDialogName] =
                "漫画书签删除确认",
            [UiTextKey.ComicReaderBookmarkDeleteUnavailable] =
                "所选书签或阅读会话已变化，未删除任何书签。",
            [UiTextKey.ComicReaderUnknownVolumeName] =
                "当前漫画",
            [UiTextKey.ComicReaderBookmarkRenamed] =
                "漫画书签已重命名；所在页面和阅读进度未改变。",
            [UiTextKey.ComicReaderBookmarkLabelPlaceholder] = "书签名称（可选）",
            [UiTextKey.ComicReaderBookmarkLabelTooLong] =
                "书签名称不能超过 256 个字符。",
            [UiTextKey.ComicReaderBookmarkSaved] = "漫画书签已保存。",
            [UiTextKey.ComicReaderBookmarksHeading] = "书签",
            [UiTextKey.ComicReaderCloseExpanded] = "关闭大视图阅读",
            [UiTextKey.ComicReaderConfirmWeakMappings] = "确认弱匹配或仅名称匹配",
            [UiTextKey.ComicReaderCustomOrderApplied] = "自定义漫画页序已保存。",
            [UiTextKey.ComicReaderDefaultBookmarkLabel] = "书签",
            [UiTextKey.ComicReaderDeleteBookmark] = "删除书签",
            [UiTextKey.ComicReaderRenameBookmark] = "重命名书签",
            [UiTextKey.ComicReaderRenameBookmarkLabelPlaceholder] =
                "书签新名称",
            [UiTextKey.ComicReaderDragDropHint] =
                "将所选页面拖到目标页；放在目标页上半部之前或下半部之后。"
                + "键盘：Ctrl+A 全选，Alt+上/下移一格，"
                + "Ctrl+Shift+R 反转所选页面，Enter 转到主选页面。",
            [UiTextKey.ComicReaderErrorFormat] = "漫画操作失败（{0}）。",
            [UiTextKey.ComicReaderExpand] = "打开大视图阅读",
            [UiTextKey.ComicReaderExpandedHeading] = "漫画阅读",
            [UiTextKey.ComicReaderGoToBookmark] = "转到书签",
            [UiTextKey.ComicReaderPreviousBookmark] = "上一个书签",
            [UiTextKey.ComicReaderNextBookmark] = "下一个书签",
            [UiTextKey.ComicReaderBookmarkNavigationHelp] =
                "仅在当前筛选后可见的书签之间跳读；单击选择一行不会自动跳转，需使用跳转命令。",
            [UiTextKey.ComicReaderBookmarkSelectionPositionFormat] =
                "当前选中书签：{0}（当前筛选列表中第 {1}/{2} 枚）",
            [UiTextKey.ComicReaderBookmarkDraftBlocksNavigation] =
                "请先完成或提交改名，或将名称恢复为已保存名称，再跳到其他书签。",
            [UiTextKey.ComicReaderBookmarkUnavailableNavigation] =
                "所选书签没有可用的页位，无法使用上一个或下一个书签跳读。",
            [UiTextKey.ComicReaderGoToPage] = "转到页面",
            [UiTextKey.ComicReaderMappingIncomplete] =
                "应用旧页序前，请为每个旧页面选择映射。",
            [UiTextKey.ComicReaderLoadMoreMappings] = "加载更多映射候选",
            [UiTextKey.ComicReaderMapPreviousOrder] = "应用映射后的旧页序",
            [UiTextKey.ComicReaderMetadataUnavailable] =
                "漫画阅读资料不可用，未创建默认进度。",
            [UiTextKey.ComicReaderMoveAfter] = "移到目标页之后",
            [UiTextKey.ComicReaderMoveBefore] = "移到目标页之前",
            [UiTextKey.ComicReaderMovePageDown] = "下移所选页面块",
            [UiTextKey.ComicReaderMovePageUp] = "上移所选页面块",
            [UiTextKey.ComicReaderMoveTargetPlaceholder] = "选择目标页",
            [UiTextKey.ComicReaderNaturalOrderRestored] = "已恢复自然页序。",
            [UiTextKey.ComicReaderNeedsReconcile] =
                "漫画来源已变化。阅读前请复核页面映射。",
            [UiTextKey.ComicReaderNextPage] = "下一页",
            [UiTextKey.ComicReaderNotFound] = "未找到漫画阅读资料。",
            [UiTextKey.ComicReaderOpenFailed] = "无法打开漫画。",
            [UiTextKey.ComicReaderOperationCancelled] = "漫画操作已取消。",
            [UiTextKey.ComicReaderOperationFailed] = "漫画操作未完成。",
            [UiTextKey.ComicReaderOrderCustom] = "自定义",
            [UiTextKey.ComicReaderOrderFormat] = "页序：{0}",
            [UiTextKey.ComicReaderOrderNatural] = "自然顺序",
            [UiTextKey.ComicReaderOrderSource] = "源归档顺序",
            [UiTextKey.ComicReaderOrderUnknown] = "未知",
            [UiTextKey.ComicReaderPageFormat] = "第 {0} 页，共 {1} 页",
            [UiTextKey.ComicReaderPageIdentityFormat] =
                "页面 ID：{0}；源顺序：{1}",
            [UiTextKey.ComicReaderPageNotFound] = "此漫画页面已不可用。",
            [UiTextKey.ComicReaderPageRangeStart] = "起页",
            [UiTextKey.ComicReaderPageRangeEnd] = "止页",
            [UiTextKey.ComicReaderPageRangeApply] = "应用范围",
            [UiTextKey.ComicReaderPageRangeInvalidFormat] =
                "请输入有效的起页和止页（1 到 {0}，且起页不大于止页）。",
            [UiTextKey.ComicReaderPageAccessibleNameFormat] = "{0}，{1}",
            [UiTextKey.ComicReaderPageSelectedSuffix] = "已选择",
            [UiTextKey.ComicReaderPagesHeading] = "页面",
            [UiTextKey.ComicReaderNoSelection] = "尚未选择页面。",
            [UiTextKey.ComicReaderPreviousPage] = "上一页",
            [UiTextKey.ComicReaderProgressSaved] = "漫画阅读位置已保存。",
            [UiTextKey.ComicReaderReadingDirection] = "阅读方向",
            [UiTextKey.ComicReaderReadingDirectionLeftToRightLabel] = "从左到右",
            [UiTextKey.ComicReaderReadingDirectionRightToLeftLabel] = "从右到左",
            [UiTextKey.ComicReaderReady] = "可以阅读。",
            [UiTextKey.ComicReaderReconciliationApplied] =
                "漫画来源核对结果已应用。",
            [UiTextKey.ComicReaderReconciliationHeading] = "复核漫画页面映射",
            [UiTextKey.ComicReaderReconciliationRejected] =
                "已拒绝漫画来源核对，阅读仍被阻止。",
            [UiTextKey.ComicReaderReconciliationSummaryFormat] =
                "{0} 个页面映射；旧来源 {1}；当前来源 {2}。",
            [UiTextKey.ComicReaderRedo] = "重做",
            [UiTextKey.ComicReaderRedoApplied] = "已重做漫画页序。",
            [UiTextKey.ComicReaderRejectReconciliation] = "拒绝来源核对",
            [UiTextKey.ComicReaderResetNatural] = "使用自然顺序",
            [UiTextKey.ComicReaderResetSource] = "使用源归档顺序",
            [UiTextKey.ComicReaderReverseSelection] = "反转所选页面",
            [UiTextKey.ComicReaderSaveBookmark] = "保存书签",
            [UiTextKey.ComicReaderServiceUnavailable] =
                "当前空间未提供漫画阅读服务。",
            [UiTextKey.ComicReaderSessionCleanupFailed] =
                "关闭漫画阅读器时发生清理问题。",
            [UiTextKey.ComicReaderSelectionSummaryFormat] = "已选择 {0} 页",
            [UiTextKey.ComicReaderSortNameAscending] = "名称自然升序",
            [UiTextKey.ComicReaderSortNameDescending] = "名称自然降序",
            [UiTextKey.ComicReaderSortTime] = "按页面时间",
            [UiTextKey.ComicReaderSortTimeAscending] = "页面时间升序",
            [UiTextKey.ComicReaderSortTimeDescending] = "页面时间降序",
            [UiTextKey.ComicReaderSourceKindChanged] =
                "漫画来源类型已变化，阅读被阻止。",
            [UiTextKey.ComicReaderSourceOrderRestored] = "已恢复源归档页序。",
            [UiTextKey.ComicReaderTransferBookmarks] = "迁移已映射的书签",
            [UiTextKey.ComicReaderTransferProgress] = "迁移已映射的阅读位置",
            [UiTextKey.ComicReaderThumbnailUnavailable] = "缩略图不可用",
            [UiTextKey.ComicReaderTimeSortUnavailable] =
                "当前漫画来源没有可信的单页时间戳，因此页面时间排序已禁用。",
            [UiTextKey.ComicReaderTimeSortAvailable] =
                "页面时间排序只使用可用的最后修改证据，不会用创建时间替代。",
            [UiTextKey.ComicReaderTimeSortUnknownWarning] =
                "未知时间的页面始终排在末尾。",
            [UiTextKey.ComicReaderTimeSortIncomparableWarning] =
                "时间证据不兼容的页面始终排在末尾。",
            [UiTextKey.ComicReaderTimeSortZoneWarning] =
                "ZIP 时间未经验证且时区未知，相对顺序不代表源时钟正确。",
            [UiTextKey.ComicReaderUnavailable] = "漫画阅读不可用。",
            [UiTextKey.ComicReaderUndo] = "撤销",
            [UiTextKey.ComicReaderUndoApplied] = "已撤销漫画页序。",
            [UiTextKey.ComicReaderUseNaturalOrder] = "使用自然顺序",
            [UiTextKey.ComicReaderUseSourceOrder] = "使用源归档顺序",
            [UiTextKey.ComicReaderWriteFailedFormat] = "漫画更新未应用（{0}）。",
            [UiTextKey.ComicReaderZoom] = "缩放"
        });

    public static InMemoryUiStringProvider Taxonomy() =>
        new(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [UiTextKey.TaxonomyKindAuthor] = "作者",
            [UiTextKey.TaxonomyKindSeries] = "系列",
            [UiTextKey.TaxonomyKindTag] = "内容标签",
            [UiTextKey.TaxonomyNameRequired] = "请输入词条名称。",
            [UiTextKey.TaxonomyCreated] = "词条已创建。",
            [UiTextKey.TaxonomyInvalidName] = "请输入有效的词条名称。",
            [UiTextKey.TaxonomySelectFirst] = "请先选择一个词条。",
            [UiTextKey.TaxonomyNameConflictRefresh] =
                "词条名称已存在，请刷新后重试。",
            [UiTextKey.TaxonomyNameConflictCanMerge] =
                "词条名称已存在，可改为合并。",
            [UiTextKey.TaxonomyNotFound] = "词条已不存在。",
            [UiTextKey.TaxonomyRenameFailed] = "重命名失败，请重试。",
            [UiTextKey.TaxonomyRenamed] = "词条已重命名。",
            [UiTextKey.TaxonomySelectToMerge] = "请先选择要合并的词条。",
            [UiTextKey.TaxonomyMerged] = "词条已合并。",
            [UiTextKey.TaxonomySelectToDelete] = "请先选择要删除的词条。",
            [UiTextKey.TaxonomyDeleted] = "词条已删除。",
            [UiTextKey.TaxonomyUndoCompleted] = "上一次词表维护已撤销。",
            [UiTextKey.TaxonomyOperationFailed] = "词条操作失败，请重试。",
            [UiTextKey.TaxonomyQueryChangedSelectionCleared] =
                "筛选条件已更改，已清除选择。",
            [UiTextKey.TaxonomyLoadFailed] = "加载词条失败，请重试。",
            [UiTextKey.TaxonomyUndoBannerFormat] =
                "可撤销上一次词表维护：影响 {0} 项资料、{1} 个词条。",
            [UiTextKey.TaxonomyDeleteBlockedFormat] =
                "所选词条中有 {0} 个仍被资料引用，不能删除。",
            [UiTextKey.TaxonomyErrorSelectionInvalid] =
                "选择已失效，请刷新后重试。",
            [UiTextKey.TaxonomyErrorNotFound] =
                "词条已不存在，请刷新后重试。",
            [UiTextKey.TaxonomyErrorKindMismatch] =
                "所选词条类型不一致，请重新选择。",
            [UiTextKey.TaxonomyErrorTargetInvalid] =
                "合并目标无效，请重新选择。",
            [UiTextKey.TaxonomyErrorNameInvalid] =
                "请输入有效的词条名称。",
            [UiTextKey.TaxonomyErrorNameConflict] =
                "目标名称已存在，请重新选择。",
            [UiTextKey.TaxonomyErrorPreviewStale] =
                "合并预览已过期，请重新确认。",
            [UiTextKey.TaxonomyErrorDeleteInUse] =
                "所选词条已被资料引用，不能删除。",
            [UiTextKey.TaxonomyErrorUndoUnavailable] =
                "当前没有可撤销的词表操作。",
            [UiTextKey.TaxonomyErrorUndoConflict] =
                "相关资料已经变化，无法安全撤销。",
            [UiTextKey.TaxonomyMaintenanceFailedFormat] =
                "{0}失败，请重试。",
            [UiTextKey.TaxonomyOperationMerge] = "合并",
            [UiTextKey.TaxonomyOperationDelete] = "删除",
            [UiTextKey.TaxonomyOperationUndo] = "撤销",
            [UiTextKey.TaxonomyCreateTermTitleFormat] =
                "新建{0}词条",
            [UiTextKey.TaxonomyRenameTermTitle] = "重命名词条",
            [UiTextKey.TaxonomyTermNamePlaceholder] = "词条名称",
            [UiTextKey.TaxonomyTermNameInputName] = "输入词条名称",
            [UiTextKey.TaxonomyNameDialogName] = "词条名称编辑对话框",
            [UiTextKey.CommonConfirm] = "确定",
            [UiTextKey.CommonCancel] = "取消"
        });

    public static InMemoryUiStringProvider Conflict() =>
        new(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [UiTextKey.CommonListSeparator] = "、",
            [UiTextKey.ConflictRegistrationIncoming] = "待入库文件",
            [UiTextKey.ConflictRegistrationRegistered] = "已登记到媒体库",
            [UiTextKey.ConflictRegistrationUnregistered] =
                "文件库中的未登记文件",
            [UiTextKey.ConflictReasonNew] = "新文件",
            [UiTextKey.ConflictReasonName] = "文件同名",
            [UiTextKey.ConflictReasonContent] = "内容相同",
            [UiTextKey.ConflictReasonConfirm] = "需要确认",
            [UiTextKey.ConflictValueUnset] = "未设置"
        });

    public static InMemoryUiStringProvider BatchMetadata() =>
        new(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [UiTextKey.BatchMetadataInvalidOperation] =
                "批量资料操作无效。",
            [UiTextKey.BatchMetadataInputInvalid] =
                "批量资料输入无效，请检查后重试。",
            [UiTextKey.BatchMetadataAddSelectionRequired] =
                "请先选择至少一个要添加的作者或标签。",
            [UiTextKey.BatchMetadataRemoveSelectionRequired] =
                "请先选择至少一个要移除的作者或标签。",
            [UiTextKey.BatchMetadataReplaceFieldRequired] =
                "请先启用至少一个要替换的字段。",
            [UiTextKey.BatchMetadataReplaceValueOrClear] =
                "已启用的替换字段必须选择资料或明确清空。",
            [UiTextKey.BatchMetadataVersionConflict] =
                "选择中的资料已变化，当前输入已保留，请重新提交。",
            [UiTextKey.BatchMetadataSelectionChanged] =
                "选择已变化，当前输入已保留，请重新选择后重试。",
            [UiTextKey.BatchMetadataIncomplete] =
                "批量修改未完成，当前输入已保留，可直接重试。",
            [UiTextKey.BatchMetadataUpdatedFormat] =
                "已修改 {0} 项资料，{1} 项无变化。"
        });

    public static InMemoryUiStringProvider LibraryBatch() =>
        new(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [UiTextKey.BatchMetadataInvalidOperation] =
                "批量资料操作无效。",
            [UiTextKey.BatchMetadataInputInvalid] =
                "批量资料输入无效，请检查后重试。",
            [UiTextKey.BatchMetadataAddSelectionRequired] =
                "请先选择至少一个要添加的作者或标签。",
            [UiTextKey.BatchMetadataRemoveSelectionRequired] =
                "请先选择至少一个要移除的作者或标签。",
            [UiTextKey.BatchMetadataReplaceFieldRequired] =
                "请先启用至少一个要替换的字段。",
            [UiTextKey.BatchMetadataReplaceValueOrClear] =
                "已启用的替换字段必须选择资料或明确清空。",
            [UiTextKey.BatchMetadataVersionConflict] =
                "选择中的资料已变化，当前输入已保留，请重新提交。",
            [UiTextKey.BatchMetadataSelectionChanged] =
                "选择已变化，当前输入已保留，请重新选择后重试。",
            [UiTextKey.BatchMetadataIncomplete] =
                "批量修改未完成，当前输入已保留，可直接重试。",
            [UiTextKey.BatchMetadataUpdatedFormat] =
                "已修改 {0} 项资料，{1} 项无变化。",
            [UiTextKey.CommonListSeparator] = "、",
            [UiTextKey.NamingRulePrefix] = "添加前缀",
            [UiTextKey.NamingRuleSuffix] = "添加后缀",
            [UiTextKey.NamingRuleReplace] = "替换文本",
            [UiTextKey.NamingRuleRemoveText] = "移除文本",
            [UiTextKey.NamingRuleRemoveBrackets] = "移除括号内容",
            [UiTextKey.NamingRuleCase] = "字母大小写",
            [UiTextKey.NamingRuleSequence] = "添加序号",
            [UiTextKey.NamingRuleMetadataTemplate] = "资料模板",
            [UiTextKey.NamingRuleUnknown] = "未知规则",
            [UiTextKey.NamingRuleSequenceSummaryFormat] =
                "{0}, +{1}, {2} 位",
            [UiTextKey.NamingErrorEmpty] = "生成的显示名称不能为空。",
            [UiTextKey.NamingErrorTooLong] = "生成的显示名称过长。",
            [UiTextKey.NamingErrorPlaceholderMissing] =
                "部分文件缺少模板所需资料。",
            [UiTextKey.NamingErrorSequenceInvalid] = "序号参数无效。",
            [UiTextKey.NamingErrorReplaceSearchEmpty] =
                "替换规则必须填写查找内容。",
            [UiTextKey.NamingErrorRemoveTextEmpty] =
                "移除规则必须填写要移除的内容。",
            [UiTextKey.NamingErrorPlaceholderUnknown] =
                "命名模板包含不支持的占位符。",
            [UiTextKey.LibraryBatchDialogPreviewInvalid] =
                "当前预览存在错误，请先修正后再应用。",
            [UiTextKey.LibraryBatchDialogPersistenceFailed] =
                "保存失败，当前输入已保留，可直接重试。",
            [UiTextKey.LibraryBatchErrorVersionConflict] =
                "选择中的资料已变化，请刷新后重试。",
            [UiTextKey.LibraryBatchErrorSelectionMissing] =
                "选择中的资料已不存在，请刷新后重试。",
            [UiTextKey.LibraryBatchDialogNoChanges] =
                "当前设置不会产生任何变化。",
            [UiTextKey.LibraryBatchDialogIncomplete] =
                "批量修改未完成，当前输入已保留，可直接重试。",
            [UiTextKey.LibraryBatchDialogCannotApply] =
                "当前设置无法应用。",
            [UiTextKey.LibraryBatchDialogUpdatedFormat] =
                "已修改 {0} 项，{1} 项无变化。",
            [UiTextKey.LibraryBatchDialogCancelled] =
                "批量修改已取消，当前输入已保留。"
        });

    public static InMemoryUiStringProvider TaxonomyMerge() =>
        new(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [UiTextKey.CommonListSeparator] = "、",
            [UiTextKey.TaxonomyMergePreselectedMissing] =
                "预设的合并目标已不存在，请重新选择。",
            [UiTextKey.TaxonomyMergeSelectTarget] =
                "请选择一个现有词条作为目标。",
            [UiTextKey.TaxonomyMergeSameKindRequired] =
                "合并目标必须属于同一种词表。",
            [UiTextKey.TaxonomyMergeSourceRequired] =
                "至少保留一个源词条才能合并。",
            [UiTextKey.TaxonomyMergeCompletedFormat] =
                "已合并词条，更新 {0} 项待入库资料和 {1} 项正式资料。",
            [UiTextKey.TaxonomyMergeCancelled] =
                "合并已取消，当前输入已保留。",
            [UiTextKey.TaxonomyMergeErrorSelectionInvalid] =
                "合并选择已失效，请重新选择。",
            [UiTextKey.TaxonomyMergeErrorNotFound] =
                "源词条或目标词条已不存在，请刷新后重试。",
            [UiTextKey.TaxonomyMergeErrorKindMismatch] =
                "源词条与目标词条必须属于同一种词表。",
            [UiTextKey.TaxonomyMergeErrorTargetInvalid] =
                "合并目标无效，请重新选择。",
            [UiTextKey.TaxonomyMergeErrorNameInvalid] =
                "请输入有效的目标名称。",
            [UiTextKey.TaxonomyMergeErrorNameConflict] =
                "该名称属于另一个词条，请将它改选为合并目标。",
            [UiTextKey.TaxonomyMergeErrorPreviewStale] =
                "合并预览已过期，请重新选择目标。",
            [UiTextKey.TaxonomyMergeErrorIncomplete] =
                "合并未完成，当前输入已保留，可直接重试。",
            [UiTextKey.TaxonomyMergeLocationInbox] = "待入库",
            [UiTextKey.TaxonomyMergeLocationLibrary] = "正式库",
            [UiTextKey.TaxonomyMergeNoRelevantTerms] = "无相关词条"
        });

    public static InMemoryUiStringProvider Inbox() =>
        new(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [UiTextKey.DataSpacesLegacyName] = "Legacy workspace",
            [UiTextKey.DataSpacesUnassigned] = "Not assigned",
            [UiTextKey.WindowTitle] = "TraceFold Media Library",
            [UiTextKey.ShellSpaceIdentityShortIdFormat] = "Space {0}",
            [UiTextKey.ShellSpaceIdentityAccessibleNameFormat] =
                "Current space: {0}; Space ID: {1}",
            [UiTextKey.ShellSpaceIdentityIdAccessibleNameFormat] =
                "Space ID: {0}",
            [UiTextKey.ShellSpaceIdentityWindowTitleFormat] =
                "{0} · {2} · {1}",
            [UiTextKey.InboxCardAccessibleNameFormat] =
                "Inbox file {0}, status {1}",
            [UiTextKey.InboxStatusQueued] = "Queued",
            [UiTextKey.InboxStatusWaitingForStability] =
                "Waiting for file to stabilize",
            [UiTextKey.InboxStatusAnalyzing] = "Analyzing",
            [UiTextKey.InboxStatusReadyToIngest] = "Ready to ingest",
            [UiTextKey.InboxStatusRequiresProcessing] =
                "Requires preprocessing",
            [UiTextKey.InboxStatusIngesting] = "Ingesting",
            [UiTextKey.InboxStatusConflictBlocked] = "Conflict",
            [UiTextKey.InboxStatusCleanupPending] = "Cleanup pending",
            [UiTextKey.InboxStatusCompleted] = "Completed",
            [UiTextKey.InboxStatusRecoveryBlocked] = "Recovery blocked",
            [UiTextKey.InboxStatusUnknown] = "Status unavailable",
            [UiTextKey.InboxProcessingStepCheckSources] =
                "Check source files",
            [UiTextKey.InboxProcessingStepMerge] =
                "Merge audio and video",
            [UiTextKey.InboxProcessingStepVerifyOutput] =
                "Verify output",
            [UiTextKey.InboxProcessingStepWaitingToStart] =
                "Waiting to start",
            [UiTextKey.InboxProcessingStepProcessing] = "Processing",
            [UiTextKey.InboxProcessingStepUnavailable] =
                "Processing step unavailable",
            [UiTextKey.InboxProcessingProgressFormat] = "{0} {1}%",
            [UiTextKey.InboxBatchMediaCountFormat] =
                "Images {0} · Videos {1}",
            [UiTextKey.InboxBatchStateSummaryFormat] =
                "Ready {0} · Requires processing {1} · Conflicts {2} "
                + "· Recovery blocked {3} · Other {4}",
            [UiTextKey.InboxBatchFilterAvailableFormat] =
                "{0} left unfinished in the last batch",
            [UiTextKey.InboxBatchFilterAppliedFormat] =
                "Showing {0} unfinished from the last batch",
            [UiTextKey.InboxBatchFilterEmpty] =
                "No incomplete items from the last batch match the current search and status.",
            [UiTextKey.InboxBatchFilterLoading] =
                "Updating the inbox list…",
            [UiTextKey.InboxBatchFilterSavePending] =
                "Edits are still pending. Save them and try the filter again.",
            [UiTextKey.InboxBatchFilterFailed] =
                "Could not refresh the list. Try again.",
            [UiTextKey.InboxBatchReviewBusy] =
                "Checking the selected files…",
            [UiTextKey.InboxBatchReviewChanged] =
                "The selection or file details changed. Review the batch again.",
            [UiTextKey.InboxBatchReviewFailed] =
                "The batch could not be previewed or confirmed. No items were submitted. Try again.",
            [UiTextKey.InboxBatchNoReady] =
                "No selected files are ready to ingest. Check their status before trying again.",
            [UiTextKey.InboxBatchResultUnknown] =
                "The batch result could not be confirmed. Refresh the inbox and check the files before trying again.",
            [UiTextKey.InboxBatchRefreshFailed] =
                "Failed to refresh the list. Refresh the inbox to check the current files.",
            [UiTextKey.InboxBatchStopRequested] =
                "Stopping after the current file finishes…",
            [UiTextKey.InboxBatchStopped] =
                "The remaining files were not started.",
            [UiTextKey.InboxScanRunning] =
                "Scanning the inbox…",
            [UiTextKey.InboxListReading] =
                "Reading the inbox list…",
            [UiTextKey.InboxListReadFailed] =
                "The inbox list or file details could not be refreshed. Retry to read them again without scanning.",
            [UiTextKey.InboxFilterReading] =
                "Applying filters…",
            [UiTextKey.InboxFilterSaveFailed] =
                "Edits could not be saved. Retry the filter to save them before updating the list.",
            [UiTextKey.InboxFilterReadFailed] =
                "Filters could not be applied. Previous rows are unavailable until the list is refreshed.",
            [UiTextKey.InboxFilterNoMatches] =
                "No inbox files match these filters.",
            [UiTextKey.InboxFilterMatchesFormat] =
                "Matching files: {0}",
            [UiTextKey.InboxNoFiles] =
                "The inbox is empty. Add files to the inbox folder, then select Refresh now.",
            [UiTextKey.InboxReadingSelection] =
                "Reading the selected files…",
            [UiTextKey.InboxDetailsReadFailed] =
                "Failed to load details. Reload the list to try again.",
            [UiTextKey.InboxMissingReviewFormat] =
                "Remove the missing record and draft metadata for “{0}” in row {1}? This cannot be undone. Files on disk will not be deleted.",
            [UiTextKey.InboxMissingReviewSpaceHeading] =
                "Space for this missing-record clear",
            [UiTextKey.InboxMissingReviewSpaceNameLabel] = "Space name",
            [UiTextKey.InboxMissingReviewSpaceIdLabel] = "Full Space ID",
            [UiTextKey.InboxMissingReviewSpaceHelp] =
                "This clear removes only this missing inbox record and draft metadata from the space bound to the current Host. Files on disk are not deleted.",
            [UiTextKey.InboxMissingSaving] =
                "Metadata edits are still pending. Finish saving them before reviewing the record.",
            [UiTextKey.InboxMissingChanged] =
                "The record changed. Nothing was cleared. Reload the list and review the record again.",
            [UiTextKey.InboxMissingAlreadyAbsent] =
                "The record is already absent. Nothing was cleared.",
            [UiTextKey.InboxMissingHistory] =
                "The record has ingest, processing or conflict history and has been kept.",
            [UiTextKey.InboxMissingUnavailable] =
                "The record could not be cleared. Reload the list and review it again.",
            [UiTextKey.InboxMissingClearing] =
                "Clearing the reviewed record…",
            [UiTextKey.InboxMissingUnknown] =
                "Could not confirm the result. Reload the list before trying again.",
            [UiTextKey.InboxMissingCancelled] =
                "Cancelled. The record was not cleared.",
            [UiTextKey.InboxBatchPreparing] =
                "Preparing to start batch ingest.",
            [UiTextKey.InboxBatchProcessingItemFormat] =
                "Processing {0}/{1}: {2}",
            [UiTextKey.InboxFilterAll] = "All states",
            [UiTextKey.InboxFilterReady] = "Ready to ingest",
            [UiTextKey.InboxFilterRequiresProcessing] =
                "Requires processing",
            [UiTextKey.InboxFilterConflict] = "Has conflicts",
            [UiTextKey.InboxStatusProcessing] = "Processing",
            [UiTextKey.InboxStatusInterrupted] = "Interrupted",
            [UiTextKey.InboxStatusSourceMissing] = "Source file missing",
            [UiTextKey.InboxStatusFailed] = "Processing failed",
            [UiTextKey.InboxLoadDetailsFailedFormat] =
                "Failed to load details: {0}",
            [UiTextKey.InboxSelectionChanged] =
                "The selection changed. Refresh and select again.",
            [UiTextKey.InboxBatchMetadataUpdatedFormat] =
                "Updated details for {0} items; {1} were unchanged.",
            [UiTextKey.InboxBatchProcessingSummaryFormat] =
                "Queued {0}; already queued {1}; no processing required {2}; "
                + "needs attention {3}.",
            [UiTextKey.InboxBatchIngestSummaryFormat] =
                "Ingested {0}; incomplete {1}.",
            [UiTextKey.InboxListRefreshFailedFormat] =
                "Failed to refresh the list: {0}",
            [UiTextKey.InboxPageNoChangeFormat] =
                "Page content did not change: {0}",
            [UiTextKey.InboxScanCompletedFormat] =
                "Scan completed: {0} files observed, {1} created, {2} updated.",
            [UiTextKey.InboxScanNoChangeFormat] =
                "Inbox check completed; page content did not change: "
                + "{0} files observed, {1} created, {2} updated.",
            [UiTextKey.InboxScanNotConfigured] =
                "Inbox scanning is not configured. "
                + "Choose the inbox and work folders in Settings.",
            [UiTextKey.InboxScanInvalidConfiguration] =
                "The inbox scan settings are invalid. "
                + "Review the folder settings.",
            [UiTextKey.InboxScanFailed] =
                "The inbox scan did not complete. "
                + "Review system diagnostics or the logs.",
            [UiTextKey.InboxMissingCleared] = "Missing record cleared.",
            [UiTextKey.InboxRecoveryCheckCompleted] =
                "Recovery check completed.",
            [UiTextKey.InboxRecoveryRetryUnsafe] =
                "This item cannot be retried safely.",
            [UiTextKey.InboxCleanupRetryCompleted] =
                "Cleanup retry completed.",
            [UiTextKey.InboxCleanupRetryStillPending] =
                "Cleanup is still pending. Check whether the source file is in use, then retry.",
            [UiTextKey.InboxCleanupRetrySourceChanged] =
                "The source file changed and was not deleted. Review the inbox item.",
            [UiTextKey.InboxCleanupRetryUnknown] =
                "The cleanup result could not be confirmed. Reload the inbox and check this item.",
            [UiTextKey.InboxCleanupRetryRefreshFailedFormat] =
                "Cleanup retry result: {0} The inbox list could not be refreshed: {1}",
            [UiTextKey.InboxRecoveryLocationOpened] =
                "Opened the file location.",
            [UiTextKey.InboxRecoveryLocationUnavailable] =
                "No recovery file location can be opened safely.",
            [UiTextKey.InboxAutomaticRefreshFailedFormat] =
                "Automatic inbox check failed: {0}",
            [UiTextKey.InboxItemMissing] =
                "This inbox item no longer exists.",
            [UiTextKey.InboxAutomaticScanFailed] =
                "Automatic scan failed. Review system diagnostics or the logs.",
            [UiTextKey.InboxConflictChanged] =
                "The conflict record changed. Refresh and try again.",
            [UiTextKey.InboxProcessingQueued] =
                "Added to the processing queue.",
            [UiTextKey.InboxProcessingAlreadyActive] =
                "This file is already being processed.",
            [UiTextKey.InboxProcessingCancelled] =
                "Queued processing cancelled.",
            [UiTextKey.InboxProcessingStopping] = "Stopping processing.",
            [UiTextKey.InboxProcessingNotEligible] =
                "This file is not eligible for preprocessing. "
                + "Review its state and source file, then try again.",
            [UiTextKey.InboxProcessingToolUnavailable] =
                "The preprocessing tool is unavailable.",
            [UiTextKey.InboxProcessingSourceMissing] =
                "The source file no longer exists.",
            [UiTextKey.InboxProcessingSourceChanged] =
                "The source file changed. Refresh again.",
            [UiTextKey.InboxProcessingShuttingDown] =
                "TraceFold is shutting down.",
            [UiTextKey.InboxProcessingFailed] =
                "Preprocessing did not complete. "
                + "Review the item status and diagnostics before retrying.",
            [UiTextKey.InboxProcessingIncomplete] =
                "The preprocessing operation did not complete.",
            [UiTextKey.InboxProcessingRestoreReconfirmationRequired] =
                "This item came from a restored backup. "
                + "Confirm its source file and previous processing intent "
                + "before starting preprocessing again.",
            [UiTextKey.InboxIngestCompleted] = "Ingest completed.",
            [UiTextKey.InboxIngestConflictBlocked] =
                "A conflict was detected and the source file was kept.",
            [UiTextKey.InboxIngestSkipped] =
                "This conflict was skipped and the source file was kept.",
            [UiTextKey.InboxIngestConflictChanged] =
                "The conflict contents changed. Confirm them again.",
            [UiTextKey.InboxIngestRequiresProcessing] =
                "Preprocessing must be completed first.",
            [UiTextKey.InboxIngestSourceMissing] =
                "The source file no longer exists.",
            [UiTextKey.InboxIngestSourceChanged] =
                "The source file changed. Refresh again.",
            [UiTextKey.InboxIngestCleanupPending] =
                "The library file was saved; source cleanup should be retried.",
            [UiTextKey.InboxIngestShuttingDown] =
                "TraceFold is shutting down; no new ingest was started.",
            [UiTextKey.InboxIngestIncomplete] =
                "Ingest did not complete. Check the item status.",
            [UiTextKey.InboxInspectorWaitingToStart] = "Waiting to start",
            [UiTextKey.InboxInspectorRecoveryBlocked] =
                "Automatic recovery is unavailable. Run the recovery check again.",
            [UiTextKey.InboxInspectorCleanupScheduled] =
                "Ingest completed; cleanup will be retried automatically.",
            [UiTextKey.InboxInspectorCleanupManual] =
                "Ingest completed; source cleanup must be retried manually.",
            [UiTextKey.InboxInspectorStateRequiresProcessing] =
                "This file must complete preprocessing first.",
            [UiTextKey.InboxInspectorStateQueued] =
                "Preprocessing is queued and the source file will remain unchanged.",
            [UiTextKey.InboxInspectorStateProcessing] =
                "A verifiable ingest file is being prepared.",
            [UiTextKey.InboxInspectorStateInterrupted] =
                "Preprocessing was interrupted. Confirm the source file before retrying.",
            [UiTextKey.InboxInspectorStateConflict] =
                "The same name or duplicate content was detected; "
                + "the source file was kept.",
            [UiTextKey.InboxInspectorStateSourceMissing] =
                "The source file no longer exists. "
                + "This stale record can be cleared.",
            [UiTextKey.InboxInspectorStateFailed] =
                "Processing failed and the source file was kept. "
                + "Confirm it before retrying.",
            [UiTextKey.InboxInspectorStateCleanupPending] =
                "The library file was saved, but source cleanup is not complete.",
            [UiTextKey.InboxInspectorStateRecoveryBlocked] =
                "Recovery evidence is ambiguous; the files remain unchanged.",
            [UiTextKey.MetadataEditorMissingDocument] =
                "No editable media record was found.",
            [UiTextKey.MetadataEditorVersionConflict] =
                "The media record changed elsewhere. Review the latest details.",
            [UiTextKey.MetadataEditorSaveFailed] =
                "The media record could not be saved. Try again."
        });
}
