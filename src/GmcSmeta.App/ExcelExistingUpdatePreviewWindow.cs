using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Explicit, non-destructive diff approval. The window never writes to SQL Server.</summary>
internal sealed class ExcelExistingUpdatePreviewWindow : Window
{
    internal sealed record ScopedComparison(
        Func<ExcelImportBlock, CancellationToken,IReadOnlyList<ExcelExistingUpdatePlan.ScopedMappingChoice>?, Task<SqlServerExcelExistingUpdate.ScopedSpecificationPreview>> Read,
        Func<SqlWriteFeedCursor?, bool> Current);

    internal sealed record ScopedApproval(SqlServerExcelExistingUpdate.ScopedSpecificationPreview Comparison,
        IReadOnlyList<int> SelectedOrdinals);

    private readonly ScopedComparison? _scopedComparison;
    private SqlServerExcelExistingUpdate.ScopedSpecificationPreview? _scopedResult;
    private ExcelExistingUpdatePlan.ScopedMappingChoice[] _mappingChoices=[];
    internal ScopedApproval? ApprovedScopedRows { get; private set; }

    private sealed record ContractChoice(long Id, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record BlockChoice(ExcelImportBlock Block)
    {
        public override string ToString() =>
            Block.Sheet + " / " + Block.FirstRow + "–" + Block.LastRow +
            " (" + Block.PositionCount + " поз.)";
    }

    private sealed record MappingChoice(ExcelExistingDbRow? Row,bool RetainsQuantity=false,int SkippedChildren=0,
        IReadOnlyList<ExcelExistingUpdatePlan.ScopedFamilyMatch>? Family=null,
        ExcelExistingUpdatePlan.ScopedMappingOffer? FamilyReview=null,bool NewChild=false,ExcelImportBlock? SourceBlock=null)
    {
        public override string ToString() => Row is null ?
            (NewChild ? "Добавить новую комплектующую к выбранному родителю (новый SQL ID)" : SkippedChildren>0 ? $"Пропустить всю группу Excel (родитель и {SkippedChildren} комплектующих)" :
                "Пропустить строку Excel — ни одна из возможных позиций КП не будет изменена") :
            SqlServerExcelExistingUpdate.ReviewNativeText(Row) +
            (RetainsQuantity ? " | только сопоставление, без записи в КП" : "") + FamilyText +
            (FamilyReview is null ? "" : FamilyReview.AllowsNewChildren ?
                "\nВыберите существующие SQL ID и отдельно каждую новую комплектующую." :
                "\nНужно выбрать SQL ID каждой комплектующей отдельно.");
        internal string FamilyText => Family is null ? "" :
            Family.Count==0 && Row?.OrdinaryFamilyChildCount is int retainedCount && retainedCount>0 ?
                $"\nКомплектующих в Excel: 0. Все {retainedCount} существующих комплектующих SQL и родитель останутся без изменений." :
            "\n"+string.Join("\n",Family.Select(pair=>pair.Existing is {} existing ?
            SqlServerExcelExistingUpdate.ReviewSourceText(SourceBlock,pair.Source)+" → "+SqlServerExcelExistingUpdate.ReviewNativeText(existing) :
            SqlServerExcelExistingUpdate.ReviewSourceText(SourceBlock,pair.Source)+" → добавить новую комплектующую")) +
            (Row?.OrdinaryFamilyChildCount is int count && count>Family.Count ?
                $"\nЕщё {count-Family.Count} комплектующих КП отсутствуют в Excel и останутся без изменений." : "");
    }

    private readonly string _connectionString;
    private readonly string _filePath;
    private readonly string _parsedFingerprint;
    private readonly bool _hasMissingFormulaCache;
    private readonly ComboBox _contracts = new() { MinWidth = 300 };
    private readonly ComboBox _blocks = new() { MinWidth = 300 };
    private readonly Button _compare = new() { Content = "Сравнить", MinWidth = 100 };
    private readonly Button _resolve = new() { Content = "Сопоставить 1:1…", MinWidth = 155, IsEnabled = false };
    private readonly Button _confirm = new()
    {
        Content = "Применить выбранные изменения", MinWidth = 220,
        IsEnabled = false
    };
    private readonly TextBlock _summary = new()
    {
        TextWrapping = TextWrapping.Wrap, Margin = LayoutSpacing.Get("LayoutPreviewNoticeInset")
    };
    private bool _busy;
    private bool _closed;
    private CancellationTokenSource? _previewCancellation;
    private readonly DataGrid _grid = new()
    {
        AutoGenerateColumns = false, IsReadOnly = false, CanUserAddRows = false,
        CanUserDeleteRows = false, SelectionMode = DataGridSelectionMode.Single,
        EnableRowVirtualization = true, EnableColumnVirtualization = true,
        MinRowHeight = 27, AlternationCount = 0, HeadersVisibility = DataGridHeadersVisibility.Column
    };

    public ExcelExistingUpdatePlan? Plan { get; private set; }

    public ExcelExistingUpdatePreviewWindow(Window owner, ExcelImportResult imported,
        IEnumerable<DocRow> docs, long? objectId, string connectionString, string filePath, string parsedFingerprint,
        ScopedComparison? scopedComparison = null)
    {
        Owner = owner;
        _scopedComparison = scopedComparison;
        _connectionString = connectionString;
        _filePath = filePath;
        _parsedFingerprint = parsedFingerprint;
        // Scoped comparison checks the selected physical block before mapping or writing.
        _hasMissingFormulaCache = scopedComparison is null && HasMissingFormulaCache(imported);
        Title = scopedComparison is null ? "Безопасное обновление существующей сметы из Excel" :
            "Сравнение КП со спецификацией Excel (S-01)";
        Width = 1330;
        Height = 760;
        MinWidth = 960;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        foreach (var doc in docs.Where(x => !objectId.HasValue || x.ObjectId == objectId.Value))
            _contracts.Items.Add(new ContractChoice(doc.Id, doc.Title));
        if (_contracts.Items.Count > 0) _contracts.SelectedIndex = 0;
        foreach (var block in imported.Blocks)
            _blocks.Items.Add(new BlockChoice(block));
        if (_blocks.Items.Count > 0) _blocks.SelectedIndex = 0;

        WorkspaceWindowUi.ApplyChrome(this);
        WorkspaceWindowUi.StyleTable(_grid);
        WorkspaceWindowUi.StyleButton(_compare, icon: "IconLabelSearch");
        WorkspaceWindowUi.StyleButton(_resolve, icon: "IconLabelEdit");
        WorkspaceWindowUi.StyleButton(_confirm, primary: true, icon: "IconLabelCheck");
        var layout = new DockPanel { Margin = LayoutSpacing.Get("LayoutDialogMargin") };
        Content = layout;
        var header = new StackPanel { Margin = LayoutSpacing.Get("LayoutFormGroupSeparatorGap") };
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        header.Children.Add(WorkspaceWindowUi.Heading(scopedComparison is null
            ? "Обновить из спецификации" : "Сравнить со спецификацией"));
        header.Children.Add(WorkspaceWindowUi.Hint("Файл: " + Path.GetFileName(filePath)));
        header.Children.Add(new TextBlock
        {
            Text = "Excel → существующее КП. Ручные цены, поставщики, формулы, примечания, КС и ДС не перезаписываются.",
            FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap
        });

        var controls = new WrapPanel { Margin = LayoutSpacing.Get("LayoutPreviewSectionGap") };
        controls.Children.Add(Caption("Документ:"));
        controls.Children.Add(_contracts);
        controls.Children.Add(Caption("Блок Excel:"));
        controls.Children.Add(_blocks);
        _compare.Margin = LayoutSpacing.Get("LayoutPreviewControlGap");
        controls.Children.Add(_compare);
        header.Children.Add(controls);

        if (imported.Notes.Count != 0)
            header.Children.Add(new TextBlock
            {
                Text = string.Join("; ", imported.Notes),
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brushes.DarkGoldenrod, Margin = LayoutSpacing.Get("LayoutCompactFooterGap")
            });
        header.Children.Add(_summary);
        _summary.Text = scopedComparison is null
            ? "Выбери документ и блок Excel, затем нажми «Сравнить». Никаких изменений до подтверждения."
            : "Выберите блок Excel и нажмите «Сравнить». Можно подтвердить выбранные объёмы или добавить все новые разделы выбранного блока целиком.";

        var footer = new WrapPanel { Margin = LayoutSpacing.Get("LayoutFormFooterGap"), HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        var cancel = new Button { Content = "Отмена", IsCancel = true, TabIndex = 8, MinWidth = 100, Margin = LayoutSpacing.Get("LayoutDialogTrailingActionGap") };
        cancel.Click += (_, _) => { DialogResult = false; };
        WorkspaceWindowUi.StyleButton(cancel);
        if (scopedComparison is null) _confirm.Click += Confirm;
        else _confirm.Click += ConfirmScopedRows;
        var safe = new Button { Content = "Выбрать безопасные", TabIndex = 4, MinWidth = 155 };
        safe.Click += (_, _) => ChooseSafe(true);
        footer.Children.Add(safe);
        var clear = new Button
        {
            Content = "Снять выбор", TabIndex = 5, MinWidth = 110, Margin = LayoutSpacing.Get("LayoutDialogTrailingActionGap")
        };
        clear.Click += (_, _) => ChooseSafe(false);
        footer.Children.Add(clear);
        _resolve.Margin = LayoutSpacing.Get("LayoutDialogTrailingActionGap");
        _resolve.Click += ResolveAmbiguous;
        WorkspaceWindowUi.StyleButton(safe, icon: "IconLabelCheck");
        WorkspaceWindowUi.StyleButton(clear);
        footer.Children.Add(_resolve);
        _confirm.Margin = LayoutSpacing.Get("LayoutDialogTrailingActionGap");
        footer.Children.Add(_confirm);
        footer.Children.Add(cancel);

        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Статус", Binding = new Binding(nameof(ExcelExistingDifference.Kind))
            { Converter = new ExcelPreviewUi.ChangeLabelConverter() },
            IsReadOnly = true, Width = 160
        });
        var template = new DataTemplate();
        var check = new FrameworkElementFactory(typeof(CheckBox));
        check.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        check.SetBinding(CheckBox.IsCheckedProperty, new Binding("Apply")
        {
            Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
        });
        check.SetBinding(CheckBox.IsEnabledProperty,
            new Binding(scopedComparison is null ? nameof(ExcelExistingDifference.SafeToApply) :
                nameof(ExcelExistingDifference.ScopedApplyAllowed)));
        template.VisualTree = check;
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Применить", CellTemplate = template, Width = 90
        });
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Excel / SQL ID", Binding = new Binding(nameof(ExcelExistingDifference.DisplayIdentity)),
            IsReadOnly = true, Width = 190
        });
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Система", Binding = new Binding(nameof(ExcelExistingDifference.DisplaySystem)),
            IsReadOnly = true, Width = 220
        });
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Наименование", Binding = new Binding(nameof(ExcelExistingDifference.DisplayName)),
            IsReadOnly = true, Width = 250
        });
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Объём до → после", Binding = new Binding(nameof(ExcelExistingDifference.DisplayQuantity)),
            IsReadOnly = true, Width = 145
        });
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Цена сохранена / в Excel", Binding = new Binding(nameof(ExcelExistingDifference.DisplayPrice)),
            IsReadOnly = true, Width = 155
        });
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Причина / последствия", Binding = new Binding(nameof(ExcelExistingDifference.Explanation)),
            IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star)
        });
        foreach (var column in _grid.Columns.OfType<DataGridTextColumn>())
            WorkspaceWindowUi.StyleColumn(column, column.Header?.ToString() switch
            {
                "Статус" or "Excel / SQL ID" => TextAlignment.Center,
                "Объём до → после" or "Цена сохранена / в Excel" => TextAlignment.Right,
                _ => TextAlignment.Left
            });
        var statusColumn = _grid.Columns.OfType<DataGridTextColumn>().Single(c => Equals(c.Header, "Статус"));
        statusColumn.ElementStyle = ExcelPreviewUi.StatusStyle(statusColumn.ElementStyle, nameof(ExcelExistingDifference.Kind),
            (ExcelExistingChangeKind.Added, "#047857"), (ExcelExistingChangeKind.Changed, "#B45309"),
            (ExcelExistingChangeKind.DeletedInSource, "#B91C1C"), (ExcelExistingChangeKind.Conflict, "#B91C1C"),
            (ExcelExistingChangeKind.Ambiguous, "#B45309"));
        _grid.Columns.OfType<DataGridTextColumn>().Single(c => Equals(c.Header, "Причина / последствия")).MinWidth = 230;
        TableColumnMenu.SetProtect(_grid, "Статус|Применить|Excel / SQL ID|Наименование|Объём до → после|Причина / последствия");
        TableColumnMenu.SetKey(_grid, "excel-update-preview");
        layout.Children.Add(_grid);
        _contracts.TabIndex = 0;
        _blocks.TabIndex = 1;
        _compare.TabIndex = 2;
        _grid.TabIndex = 3;
        if (scopedComparison is not null)
        {
            _grid.IsReadOnly = true;
            _grid.Columns[1].Visibility = Visibility.Collapsed; // Until the owned batch has passed preflight.
            safe.Visibility = clear.Visibility = _resolve.Visibility = Visibility.Collapsed;
            cancel.Content = "Закрыть";
            _confirm.Content = "Применить объёмы";
            ToolTipService.SetShowOnDisabled(_confirm, true);
            _grid.AddHandler(CheckBox.ClickEvent, new RoutedEventHandler((_, _) => UpdateScopedConfirm()), true);
            _grid.SelectionChanged += (_,_) => UpdateScopedConfirm();
            UpdateScopedConfirm();
        }
        _resolve.TabIndex = 6;
        _confirm.TabIndex = 7;
        Loaded += (_, _) => _contracts.Focus();

        _contracts.SelectionChanged += (_, _) => ResetPlan();
        _blocks.SelectionChanged += (_, _) => ResetPlan();
        _compare.Click += async (_, _) =>
        {
            if (_closed || _busy || _contracts.SelectedItem is not ContractChoice contract ||
                _blocks.SelectedItem is not BlockChoice block) return;
            ResetPlan();
            SetBusy(true);
            _summary.Text = "Сравнение…";
            using var cancellation = new CancellationTokenSource();
            _previewCancellation = cancellation;
            var token = cancellation.Token;
            try
            {
                if (scopedComparison is { } preview)
                {
                    if (!preview.Current(null))
                    {
                        _summary.Text = "Исходное КП изменилось. Закройте окно и откройте сравнение заново.";
                        return;
                    }
                    var comparison = await preview.Read(block.Block, token,null);
                    if (_closed || token.IsCancellationRequested ||
                        !ReferenceEquals(_contracts.SelectedItem, contract) ||
                        !ReferenceEquals(_blocks.SelectedItem, block)) return;
                    if (!preview.Current(comparison.Cursor))
                    {
                        _summary.Text = "Исходное КП изменилось. Результат сравнения не показан.";
                        return;
                    }
                    // A scoped selection can never populate legacy Plan.
                    _scopedResult = comparison;
                    _grid.ItemsSource = comparison.Differences;
                    _summary.Text = comparison.Summary + ". КП не изменено. " +
                        (comparison.NewSection is not null ? "Все новые разделы выбранного блока добавляются и отменяются одной операцией." : comparison.ApplyEvidence is null ? comparison.ApplyUnavailableReason :
                            "Отметьте строки для изменения объёма. Цены, поставщики и текст сметы не меняются.");
                    if (_hasMissingFormulaCache)
                        _summary.Text += " Запись недоступна: в файле формулы без сохранённых результатов или с ошибками расчёта или ссылок.";
                    return;
                }
                var result = await Task.Run(() =>
                {
                    var plan = SqlServerExcelExistingUpdate.Prepare(
                        _connectionString, contract.Id, _filePath, new[] { block.Block }, token);
                    if (!string.Equals(plan.FileSha256, _parsedFingerprint, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Файл Excel изменён после первоначального разбора.");
                    var groups = plan.Differences.GroupBy(x => x.Kind)
                        .Select(g => g.Key + ": " + g.Count());
                    return (Plan: plan, Summary: string.Join("  |  ", groups),
                        HasSafe: plan.Differences.Any(x => x.SafeToApply));
                }, token);
                if (_closed || token.IsCancellationRequested ||
                    !ReferenceEquals(_contracts.SelectedItem, contract) ||
                    !ReferenceEquals(_blocks.SelectedItem, block)) return;
                PublishPlan(result.Plan, result.HasSafe);
                _summary.Text = result.Summary +
                    ". Отсутствующие в Excel строки останутся на месте. " +
                    "Конфликты пропускаются; без подтверждённого исходного объёма нужен выбор каждой строки вручную.";
                if (_hasMissingFormulaCache)
                    _summary.Text += " Запись заблокирована: есть формулы без сохранённых результатов или с ошибками расчёта или ссылок.";
            }
            catch (Exception ex)
            {
                if (_closed || token.IsCancellationRequested) return;
                MessageBox.Show(this, ex.Message, "Не удалось сравнить смету",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                _summary.Text = "Сравнение не выполнено. SQL не изменён.";
            }
            finally
            {
                if (ReferenceEquals(_previewCancellation, cancellation)) _previewCancellation = null;
                if (!_closed) SetBusy(false);
            }
        };
    }

    private static bool HasMissingFormulaCache(ExcelImportResult result) =>
        result.Notes.Any(s => s.Contains("Формулы без сохранённого результата",
            StringComparison.OrdinalIgnoreCase));

    private static TextBlock Caption(string value) => new()
    {
        Text = value, VerticalAlignment = VerticalAlignment.Center,
        Margin = LayoutSpacing.Get("LayoutPreviewControlCaptionGap")
    };

    private bool _hasSafeChanges;

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _compare.IsEnabled = _contracts.IsEnabled = _blocks.IsEnabled = _grid.IsEnabled = !busy;
        _resolve.IsEnabled = !busy && Plan is not null;
        if (_scopedComparison is null)
            _confirm.IsEnabled = !busy && _hasSafeChanges && !_hasMissingFormulaCache;
        else UpdateScopedConfirm();
    }

    private void PublishPlan(ExcelExistingUpdatePlan plan, bool hasSafe)
    {
        Plan = plan;
        _hasSafeChanges = hasSafe;
        // One binding update, not a notification for every difference.
        _grid.ItemsSource = plan.Differences;
    }

    private void ResetPlan()
    {
        Plan = null;
        _scopedResult = null;
        _mappingChoices=[];
        ApprovedScopedRows = null;
        _hasSafeChanges = false;
        _grid.ItemsSource = null;
        _confirm.IsEnabled = false;
        _resolve.IsEnabled = false;
        if (_scopedComparison is not null) UpdateScopedConfirm();
    }

    private static int[] SelectedScopedOrdinals(SqlServerExcelExistingUpdate.ScopedSpecificationPreview result) =>
        result.Differences.Where(row => row.Apply && row.ScopedApplyAllowed && row.Source is not null)
            .Select(row => row.Source!.Ordinal).Order().ToArray();

    private void UpdateScopedConfirm()
    {
        if (_scopedComparison is null) return;
        var result = _scopedResult;
        var mapping=result?.Mapping;
        _resolve.Visibility=mapping is null ? Visibility.Collapsed : Visibility.Visible;
        _resolve.IsEnabled=!_busy && !_hasMissingFormulaCache && mapping is not null && _scopedComparison.Current(result!.Cursor) &&
            _grid.SelectedItem is ExcelExistingDifference row && mapping.For(row.Source) is not null;
        var reason = _hasMissingFormulaCache ? "В файле формулы без сохранённых результатов или с ошибками расчёта или ссылок." :
            result is null ? "Сначала выполните сравнение." :
            result.ApplyEvidence is null && result.NewSection is null ? result.ApplyUnavailableReason :
            !_scopedComparison.Current(result.Cursor) ? "КП изменилось после сравнения." : null;
        var count = reason is null ? SelectedScopedOrdinals(result!).Length : 0;
        var available = reason is null && !_busy;
        if (result?.NewSection is { } section)
        {
            _grid.IsReadOnly=true;
            _grid.Columns[1].Visibility=Visibility.Collapsed;
            _confirm.Content=$"Добавить {section.SectionDescription}"+(section.ChangedQuantities>0 ? $" и изменить объёмы ({section.ChangedQuantities})" : "");
            _confirm.ToolTip=reason;
            _confirm.IsEnabled=available;
            return;
        }
        _confirm.Content="Применить выбранные объёмы";
        _grid.IsReadOnly = !available;
        _grid.Columns[1].Visibility = reason is not null ? Visibility.Collapsed : Visibility.Visible;
        _confirm.IsEnabled = available && count is >= 1 and <= ScopedExcelQuantityBatchEvidence.MaxSelected;
        _confirm.ToolTip = reason ?? (_busy ? "Сравнение ещё выполняется." :
            count is >= 1 and <= ScopedExcelQuantityBatchEvidence.MaxSelected ? null : "Отметьте от 1 до 32 подтверждённых строк.");
    }

    private static string FormulaConfirmation(SqlServerExcelExistingUpdate.ScopedSpecificationPreview preview) =>
        preview.FormulaReview.Length==0 ? "" : preview.FormulaReview+"\nПодтверждайте запись только после сверки.\n\n";

    private void ConfirmScopedRows(object sender, RoutedEventArgs e)
    {
        if (!_closed && !_busy && !_hasMissingFormulaCache && _confirm.IsEnabled &&
            _scopedResult is { NewSection: { } section } whole && _scopedComparison is { } current &&
            current.Current(whole.Cursor))
        {
            if (MessageBox.Show(this,FormulaConfirmation(whole)+$"Добавить {section.SectionDescription}" +
                (section.AddsExistingRoot ? "? " : $" со всеми позициями ({section.SectionRows})? ") +
                (section.ChangedQuantities>0 ? $"Одновременно записать новые объёмы для {section.ChangedQuantities} проверенных строк? Цены, примечания и прочие поля КП не изменятся." :
                "Существующие строки и цены не изменятся.")+section.NewCatalogNotice,"Подтверждение Excel",MessageBoxButton.YesNo,
                MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes && !_closed && !_busy &&
                ReferenceEquals(whole,_scopedResult) && current.Current(whole.Cursor))
            { ApprovedScopedRows=new(whole,[]); DialogResult=true; }
            return;
        }
        if (_closed || _busy || _hasMissingFormulaCache || !_confirm.IsEnabled ||
            _scopedComparison is not { } scope || _scopedResult is not { ApplyEvidence: not null } result ||
            !scope.Current(result.Cursor) || !CommitGrid()) return;
        var ordinals = SelectedScopedOrdinals(result);
        if (ordinals.Length is < 1 or > ScopedExcelQuantityBatchEvidence.MaxSelected) return;
        // Exact checked subset, not the live grid selection. The modal can
        // pump dispatcher callbacks, so recheck its input after confirmation.
        if (MessageBox.Show(this,
                FormulaConfirmation(result)+$"Записать новые объёмы для {ordinals.Length} строк текущего КП? " +
                "Цены, поставщики, примечания и состав позиций не меняются.",
                "Подтверждение Excel", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        if (_closed || _busy || !ReferenceEquals(_scopedResult, result) || !scope.Current(result.Cursor) ||
            !ordinals.SequenceEqual(SelectedScopedOrdinals(result)))
        {
            _summary.Text = "Сравнение или выбор изменились. Подтвердите заново.";
            UpdateScopedConfirm();
            return;
        }
        ApprovedScopedRows = new(result, Array.AsReadOnly(ordinals));
        DialogResult = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _previewCancellation?.Cancel();
        base.OnClosed(e);
    }

    private async void ResolveAmbiguous(object sender, RoutedEventArgs e)
    {
        if (_closed || _busy) return;
        if (_scopedComparison is { } scope)
        {
            if (_scopedResult is not { Mapping:{ } offer } shown || !scope.Current(shown.Cursor) || _hasMissingFormulaCache ||
                _grid.SelectedItem is not ExcelExistingDifference row || offer.For(row.Source) is not { } pair) return;
            SetBusy(true);
            try { ShowMappingDialog(null,pair.Source,offer.Available(pair,_mappingChoices),shown); }
            finally { if(!_closed)SetBusy(false); }
            return;
        }
        if (Plan is not { } plan || _grid.SelectedItem is not ExcelExistingDifference target ||
            !target.CanMap || target.Source is null)
        {
            MessageBox.Show(this, "Выбери новую, неоднозначную или старую строку без исходной маркировки.",
                "Сопоставление 1:1", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!CommitGrid()) return;
        var source = target.Source;
        SetBusy(true);
        using var cancellation = new CancellationTokenSource();
        _previewCancellation = cancellation;
        var token = cancellation.Token;
        try
        {
            var candidates = await Task.Run(() => plan.MappingCandidates(source.Ordinal, token), token);
            if (_closed || token.IsCancellationRequested || !ReferenceEquals(Plan, plan)) return;
            ShowMappingDialog(plan, source, candidates);
        }
        catch (Exception error)
        {
            if (!_closed && !token.IsCancellationRequested)
                MessageBox.Show(this, error.Message, "Соответствие отклонено",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (ReferenceEquals(_previewCancellation, cancellation)) _previewCancellation = null;
            if (!_closed) SetBusy(false);
        }
    }

    // The parent ID alone cannot resolve renamed or indistinguishable children.
    // Reuse the same 1:1 offer: no preselected native row and no partial family.
    private static IReadOnlyList<ExcelExistingUpdatePlan.ScopedFamilyMatch>? ReviewFamilyMembers(
        Window owner,ExcelExistingUpdatePlan.ScopedMappingOffer offer,ExcelImportBlock? sourceBlock)
    {
        var dialog=new Window {Owner=owner,Title="Соответствие комплектующих",Width=860,Height=480,
            MinWidth=650,MinHeight=300,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        WorkspaceWindowUi.ApplyChrome(dialog);
        var panel=new DockPanel {Margin=LayoutSpacing.Get("LayoutCompactDialogInset")};
        dialog.Content=panel;
        var info=new TextBlock {Text=(offer.AllowsNewChildren ?
            $"Сопоставьте все {offer.RequiredNativeChildren!.Count} существующих комплектующих и отдельно отметьте {offer.Rows.Count-offer.RequiredNativeChildren.Count} новых. " :
            "Выберите отдельный SQL ID для каждой строки Excel. ") +
            "Все существующие комплектующие выбранного родителя сохранят текущие имена, объёмы и цены.",TextWrapping=TextWrapping.Wrap,
            Margin=LayoutSpacing.Get("LayoutDialogIntroGap")};
        DockPanel.SetDock(info,Dock.Top);panel.Children.Add(info);
        var buttons=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,
            Margin=LayoutSpacing.Get("LayoutFormFooterGap")};
        DockPanel.SetDock(buttons,Dock.Bottom);panel.Children.Add(buttons);
        var accept=new Button {Content="Подтвердить комплектующие",IsEnabled=false,MinWidth=180};
        var cancel=new Button {Content="Отмена",IsCancel=true,MinWidth=100,Margin=LayoutSpacing.Get("LayoutDialogTrailingActionGap")};
        WorkspaceWindowUi.StyleButton(accept,primary:true,icon:"IconLabelCheck");WorkspaceWindowUi.StyleButton(cancel);
        buttons.Children.Add(accept);buttons.Children.Add(cancel);
        var rows=new StackPanel();panel.Children.Add(new ScrollViewer {Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        var selectors=new List<(ExcelExistingUpdatePlan.ScopedMappingRow Source,ComboBox Selector)>();
        IReadOnlyList<ExcelExistingUpdatePlan.ScopedFamilyMatch>? Pairs()
        {
            var pairs=selectors.Where(row=>row.Selector.SelectedItem is MappingChoice {Row:not null} or MappingChoice {NewChild:true})
                .Select(row=>new ExcelExistingUpdatePlan.ScopedFamilyMatch(row.Source.Source,((MappingChoice)row.Selector.SelectedItem).Row)).ToArray();
            return pairs.Length==offer.Rows.Count && offer.CanCompleteFamily(pairs.Select(pair=>
                new ExcelExistingUpdatePlan.ScopedFamilyChoice(pair.Source.Ordinal,pair.Existing?.Id)).ToArray()) ? pairs:null;
        }
        foreach(var row in offer.Rows)
        {
            rows.Children.Add(new TextBlock {Text=SqlServerExcelExistingUpdate.ReviewSourceText(sourceBlock,row.Source),
                TextWrapping=TextWrapping.Wrap,Margin=LayoutSpacing.Get("LayoutDialogIntroGap")});
            var candidates=row.Candidates.Select(candidate=>new MappingChoice(candidate,RetainsQuantity:true));
            if(offer.AllowsNewChildren)candidates=candidates.Append(new MappingChoice(null,NewChild:true));
            var selector=new ComboBox {ItemsSource=candidates.ToArray(),
                SelectedIndex=-1,HorizontalAlignment=HorizontalAlignment.Stretch};
            selectors.Add((row,selector));rows.Children.Add(selector);
            selector.SelectionChanged+=(_,_)=>accept.IsEnabled=Pairs() is not null;
        }
        accept.Click+=(_,_)=>{if(Pairs() is not null)dialog.DialogResult=true;};
        cancel.Click+=(_,_)=>dialog.DialogResult=false;
        // Footer is docked before the scrolling fields. Explicit keyboard
        // order keeps the first unresolved physical source row as the anchor.
        Control initial=selectors.Count>0 ? selectors[0].Selector : cancel;
        ModalFormKeyboard.Configure(dialog,initial,cancel,
            selectors.Select(row=>(Control)row.Selector).Append(accept).Append(cancel).ToArray());
        return dialog.ShowDialog()==true ? Pairs():null;
    }

    private void ShowMappingDialog(ExcelExistingUpdatePlan? plan, ExcelExistingSourceRow source,
        IReadOnlyList<ExcelExistingDbRow> candidates,SqlServerExcelExistingUpdate.ScopedSpecificationPreview? shown=null)
    {
        if (candidates.Count == 0 && shown is null)
        {
            MessageBox.Show(this,
                "Нет свободных кандидатов в том же разделе с той же единицей измерения. " +
                "Изменение stable ID, перенос системы и m:n здесь запрещены. Строка останется SKIP.",
                "Нет безопасного соответствия", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dialog = new Window
        {
            Owner = this, Title = "Подтверждение соответствия Excel → SQL",
            Width = 860, Height = 420, MinWidth = 650, MinHeight = 330,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        WorkspaceWindowUi.ApplyChrome(dialog);
        var panel = new DockPanel { Margin = LayoutSpacing.Get("LayoutCompactDialogInset") };
        dialog.Content = panel;
        var sourceBlock=(_blocks.SelectedItem as BlockChoice)?.Block;
        var info = new TextBlock
        {
            Text = SqlServerExcelExistingUpdate.ReviewSourceText(sourceBlock,source) +
                (shown is null ? "\nВыбери ровно одну SQL-позицию." : "\nВыбери ровно одну SQL-позицию или явно пропусти эту строку Excel.") +
                " Ручная маркировка, цены, формулы и связанные документы не изменятся. " +
                "После сопоставления все галочки сбрасываются.",
            TextWrapping = TextWrapping.Wrap, Margin = LayoutSpacing.Get("LayoutDialogIntroGap")
        };
        DockPanel.SetDock(info, Dock.Top);
        panel.Children.Add(info);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = LayoutSpacing.Get("LayoutFormFooterGap")
        };
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        var accept = new Button { Content = shown is null ? "Подтвердить 1:1" : "Подтвердить выбор", MinWidth = 150, TabIndex = 1, IsEnabled = false };
        var cancel = new Button { Content = shown is null ? "Оставить SKIP" : "Отмена", IsCancel = true, TabIndex = 2, MinWidth = 130, Margin = LayoutSpacing.Get("LayoutDialogTrailingActionGap") };
        WorkspaceWindowUi.StyleButton(accept, primary: true, icon: "IconLabelCheck");
        WorkspaceWindowUi.StyleButton(cancel);
        buttons.Children.Add(accept);
        buttons.Children.Add(cancel);
        cancel.Click += (_, _) => dialog.DialogResult = false;

        var offered=shown?.Mapping?.For(source);
        var options=candidates.Select(row=>new MappingChoice(row,shown is not null &&
            (offered?.FamilyFor(row.Id) is not null || offered?.FamilyReviewFor(row.Id) is not null || ExcelExistingUpdatePlan.RetainsReviewedQuantity(source,row)),
            Family:offered?.FamilyFor(row.Id),FamilyReview:offered?.FamilyReviewFor(row.Id),SourceBlock:sourceBlock));
        int skippedChildren=offered?.CoveredFamily?.Count??0;
        if(shown is not null)options=options.Append(new MappingChoice(null,SkippedChildren:skippedChildren));
        var choices = new ListBox { TabIndex = 0, ItemsSource = options.ToArray() };
        ScrollViewer.SetHorizontalScrollBarVisibility(choices, ScrollBarVisibility.Disabled);
        var itemStyle = new Style(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, LayoutSpacing.Get("LayoutListItemPadding")));
        itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        choices.ItemContainerStyle = itemStyle;
        var itemTemplate = new DataTemplate();
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding());
        text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        itemTemplate.VisualTree = text;
        choices.ItemTemplate = itemTemplate;
        choices.SelectedIndex = -1;
        panel.Children.Add(choices);
        bool dialogClosed = false;
        bool mapping = false;
        choices.SelectionChanged += (_, _) => accept.IsEnabled = !mapping && choices.SelectedItem is MappingChoice;
        dialog.Loaded += (_, _) => choices.Focus();
        CancellationTokenSource? mappingCancellation = null;
        dialog.Closed += (_, _) =>
        {
            dialogClosed = true;
            mappingCancellation?.Cancel();
        };
        accept.Click += async (_, _) =>
        {
            if (mapping || dialogClosed || _closed || choices.SelectedItem is not MappingChoice chosen) return;
            var old = chosen.Row;
            if(old is null && shown is null)return;
            if(chosen.FamilyReview is {} familyReview)
            {
                var reviewed=ReviewFamilyMembers(dialog,familyReview,sourceBlock);
                if(reviewed is null || dialogClosed || _closed)return;
                chosen=chosen with {Family=reviewed};
            }
            if (MessageBox.Show(dialog,
                    SqlServerExcelExistingUpdate.ReviewSourceText(sourceBlock,source) +
                    (old is null ? chosen.SkippedChildren>0 ?
                        $"\n\nПропустить всю группу: родителя и {chosen.SkippedChildren} комплектующих? Состав КП останется без изменений." :
                        "\n\nПропустить эту входящую строку? Все возможные позиции КП останутся без изменений. Остальной подтверждённый пакет можно применить отдельно." :
                    "\n" + SqlServerExcelExistingUpdate.ReviewNativeText(old) +
                    (chosen.Family is not null ? chosen.FamilyText +
                        (chosen.Family.Any(pair=>pair.Existing is null) ?
                            "\n\nПодтвердить сопоставления и добавление новых комплектующих именно к выбранному SQL-родителю? Существующие строки и цены останутся без изменения." :
                            "\n\nПодтвердить все перечисленные пары? Вся семья останется без записи; объёмы, имена, цены и прочие поля КП не изменятся.") :
                    "\n\nЗафиксировать исключительно это соответствие 1:1? " +
                    (shown is null ? "После применения отмеченной строки новое имя источника запомнится. До применения изменений в БД нет." :
                     ExcelExistingUpdatePlan.IsReviewedRename(source,old) ?
                        "После отдельного применения запомнится новое исходное имя Excel. Маркировка и цены КП не изменятся; ручной объём и его прежняя исходная метка сохранятся." :
                     chosen.RetainsQuantity ? "Сопоставление только для сравнения. Текущий объём, происхождение и остальные поля выбранной позиции останутся без записи." :
                     "Будет отмечено соответствие только для этого сравнения. Объём запишется лишь после отдельного выбора и подтверждения."))),
                    "Ручное соответствие", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) !=
                MessageBoxResult.Yes) return;
            mapping = true;
            using var cancellation = new CancellationTokenSource();
            mappingCancellation = cancellation;
            var token = cancellation.Token;
            accept.IsEnabled = choices.IsEnabled = false;
            try
            {
                if(shown?.Mapping is { } offer && _scopedComparison is { } scope && _blocks.SelectedItem is BlockChoice block)
                {
                    if(!ReferenceEquals(_scopedResult,shown) || !scope.Current(shown.Cursor))return;
                    var pairs=offer.Choose(_mappingChoices,source.Ordinal,old?.Id??0,chosen.Family);
                    if(pairs.Length!=offer.Rows.Count)
                    {
                        _mappingChoices=pairs;
                        _summary.Text=$"Рассмотрено {pairs.Length} из {offer.Rows.Count}: "+
                            string.Join("; ",pairs.Select(c=>$"Excel {offer.Rows.First(r=>r.Source.Ordinal==c.Ordinal).Source.SourceRow} → "+(c.Skipped ? "пропуск" : $"SQL {c.ExistingId}")))+
                            ". Выберите следующую строку. «Сравнить» сбросит выбор. КП не изменено.";
                        dialog.DialogResult=true;
                        return;
                    }
                    var reviewed=await scope.Read(block.Block,token,pairs);
                    if(dialogClosed || _closed || token.IsCancellationRequested || !ReferenceEquals(_scopedResult,shown) ||
                        !ReferenceEquals(_blocks.SelectedItem,block) || !scope.Current(reviewed.Cursor))return;
                    _mappingChoices=[];
                    _scopedResult=reviewed;
                    _grid.ItemsSource=reviewed.Differences;
                    _summary.Text=reviewed.NewSection is not null ?
                        $"Сопоставлено: {pairs.Count(c=>!c.Skipped)}, пропущено: {pairs.Count(c=>c.Skipped)}. {reviewed.Summary}\nSQL ID указаны в таблице. Подтвердите пакет целиком. КП не изменено." :
                        reviewed.ApplyEvidence is null ? reviewed.ApplyUnavailableReason :
                        $"Сопоставлено: {pairs.Count(c=>!c.Skipped)}, пропущено: {pairs.Count(c=>c.Skipped)}. {reviewed.Summary}\nSQL ID указаны в таблице. Отметьте нужные объёмы и подтвердите применение. КП не изменено.";
                    dialog.DialogResult=true;
                    return;
                }
                if(plan is null || old is null)return;
                var result = await Task.Run(() =>
                {
                    var mapped = plan.WithExplicitMapping(source.Ordinal, old.Id, token);
                    return (Plan: mapped, HasSafe: mapped.Differences.Any(x => x.SafeToApply));
                }, token);
                if (dialogClosed || _closed || token.IsCancellationRequested || !ReferenceEquals(Plan, plan)) return;
                PublishPlan(result.Plan, result.HasSafe);
                _summary.Text = "Сопоставление запомнится после применения отмеченной строки. " +
                    "Выбор изменений сброшен: отметь нужную строку отдельно. " +
                    "Ни одна SQL-запись ещё не изменена.";
                dialog.DialogResult = true;
            }
            catch (Exception error)
            {
                if (!dialogClosed && !_closed && !token.IsCancellationRequested)
                    MessageBox.Show(dialog, error.Message, "Соответствие отклонено",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                mappingCancellation = null;
                mapping = false;
                if (!dialogClosed && !_closed)
                {
                    choices.IsEnabled = true;
                    accept.IsEnabled = choices.SelectedItem is MappingChoice;
                }
            }
        };
        dialog.ShowDialog();
    }

    private void ChooseSafe(bool selected)
    {
        if (_closed || _busy || Plan is not { } plan || !CommitGrid()) return;
        var changed = false;
        foreach (var row in plan.Differences)
        {
            var apply = selected && row.SafeForBulk;
            if (row.Apply == apply) continue;
            row.Apply = apply;
            changed = true;
        }
        if (changed) _grid.Items.Refresh();
    }

    private bool CommitGrid() =>
        GridEditInteraction.TryCommitEditor(_grid);

    private void Confirm(object sender, RoutedEventArgs e)
    {
        if (_closed || _busy || _hasMissingFormulaCache || Plan is not { } plan || !CommitGrid()) return;
        try
        {
            var selected = plan.Selected();
            if (selected.Any(x => !x.SafeToApply)) throw new InvalidOperationException("Есть неразрешённый конфликт.");
            var confirmed = MessageBox.Show(this,
                "Применить " + selected.Count + " изменений в существующее КП?\n" +
                "Цены, поставщики и примечания существующих строк не изменятся. " +
                "Удаление отсутствующих в Excel позиций не выполняется.",
                "Подтверждение Excel", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (confirmed == MessageBoxResult.Yes) DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Нельзя применить", MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }
}
