using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private async void CopySection_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedReadNonce is not null)
        {
            await CopyScopedSystemAsync();
            return;
        }
        if (_estimate is not { Locked: false } snapshot ||
            Window.GetWindow(this) is not MainWindow main || _doc.StageRest) return;
        var displayedRevision = _serverRevision;
        var sourceBaseline = MoveWriteBaseline(displayedRevision);
        if (sourceBaseline is null || sourceBaseline.ContractId != _contractId)
        {
            SetStatus("Дождитесь сверки исходной сметы с SQL Server.", true);
            return;
        }
        var selected = EstimateGrid.SelectedItem as EditableEstimateRow;
        var selection = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        var source = CopySourceSystem(selected);
        bool Current() => CanChangeHeader(snapshot, displayedRevision, false) &&
            ReferenceEquals(selected, EstimateGrid.SelectedItem) &&
            EstimateGrid.SelectedItems.OfType<EditableEstimateRow>()
                .SequenceEqual(selection, ReferenceEqualityComparer.Instance) &&
            source is not null && ReferenceEquals(CopySourceSystem(selected), source);
        if (!Current() || source is null)
        {
            SetStatus("Выберите систему или её позицию и дождитесь сохранения.", true);
            return;
        }
        var systemId = source.Source.SystemId;
        DocRow[] destinations;
        try
        {
            destinations = await Task.Run(() =>
            {
                using var conn = SqlServerDatabase.Open(_sqlConnectionString);
                // Advisory list: the actual scopes are checked again before writing.
                var docs = Workspace.ReadObjectDocumentMetadata(conn, _objectId);
                return docs.Where(d => SystemCopySource.CanReceive(d, _objectId)).ToArray();
            });
        }
        catch (Exception ex) { SetStatus("Копирование недоступно: " + ex.Message, true); return; }
        if (!Current()) return;
        destinations = destinations.Where(d => main.CanReceiveSystemCopy(d, _contractId, _objectId)).ToArray();
        if (destinations.Length == 0) { SetStatus("Нет доступного документа назначения.", true); return; }

        var existing = _rows.Where(r => r.IsSystem).Select(r => r.Name).ToList();
        var dialog = new SystemCopyDialog(main, source.Name,
            SqlServerSystemCopy.SuggestName(source.Name, existing), destinations, _contractId);
        if (dialog.ShowDialog() != true || dialog.Target is not { } target) return;
        if (!Current() || !main.CanReceiveSystemCopy(target, _contractId, _objectId)) return;
        var newName = dialog.NewName;
        CellWriteBaseline? targetBaseline = null;
        if (target.Id != _contractId)
        {
            try
            {
                var targetScope = await Task.Run(() =>
                {
                    using var conn = SqlServerDatabase.Open(_sqlConnectionString);
                    var revision = SqlServerDatabase.Revision(conn);
                    var metadata = Workspace.ReadDocumentMetadata(conn, target.Id);
                    var baseline = SqlServerDatabase.ReadCellWriteBaseline(conn, null, target.Id);
                    if (metadata is null || baseline is null || string.IsNullOrWhiteSpace(revision) ||
                        SqlServerDatabase.Revision(conn) != revision)
                        throw new InvalidOperationException("Не удалось сверить назначение. Повторите выбор.");
                    return (Metadata: metadata, Baseline: baseline);
                });
                if (!Current() || !main.CanReceiveSystemCopy(targetScope.Metadata, _contractId, _objectId))
                    return;
                // Pin the destination before final confirmation, not afterwards.
                targetBaseline = targetScope.Baseline;
                if (MessageBox.Show(main, $"Скопировать систему «{source.Name}» в «{targetScope.Metadata.Title}» как «{newName}»?",
                    "Подтверждение копирования", MessageBoxButton.YesNo, MessageBoxImage.Question,
                    MessageBoxResult.No) != MessageBoxResult.Yes) return;
                if (!Current() || !main.CanReceiveSystemCopy(targetScope.Metadata, _contractId, _objectId))
                    return;
            }
            catch (Exception ex) { SetStatus("Назначение недоступно: " + ex.Message, true); return; }
        }
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        SetStatus("Копирование системы…", false);
        await _writeLock.WaitAsync();
        var saved = false;
        var dispatched = false;
        var receiptReceived = false;
        try
        {
            if (!CommandWriteCurrent(snapshot, displayedRevision) || !ReferenceEquals(selected, EstimateGrid.SelectedItem) ||
                !EstimateGrid.SelectedItems.OfType<EditableEstimateRow>()
                    .SequenceEqual(selection, ReferenceEqualityComparer.Instance) ||
                !main.CanEditEstimateHeader(_contractId, _objectId) ||
                (target.Id != _contractId && !main.CanReceiveSystemCopy(target, _contractId, _objectId)))
                throw new InvalidOperationException("Выбор или документ изменились.");
            dispatched = true;
            var result = await Task.Run(() => SqlServerSystemCopy.CopySystemTo(_sqlConnectionString,
                _contractId, systemId, target.Id, newName, displayedRevision, sourceBaseline, targetBaseline));
            receiptReceived = true;
            if (!result.Save.Saved || result.SystemId is not long newId)
                throw new InvalidOperationException(result.Save.Error ?? "Копирование не подтверждено.");
            _saveAwaitingReadback = true;
            if (target.Id == _contractId)
            {
                AcceptMoveReceipt(result.Save);
                _focusSystemAfterReload = checked((int)newId);
                if (!_detached && !string.IsNullOrEmpty(EstimateSearch.Text)) EstimateSearch.Clear();
            }
            else
            {
                // Destination writer is not reserved; do not manufacture Undo.
                MainWindow.Undo?.Forget(target.Id);
                _cellCommittedImage = null;
                _cellWriteBaseline = null;
                _serverRevision = result.Save.Revision;
            }
            saved = true;
        }
        catch (Exception ex)
        {
            if (dispatched && !receiptReceived)
            {
                ForgetAmbiguousDraftHistory();
                if (target.Id != _contractId)
                {
                    MainWindow.Undo?.Forget(target.Id);
                    try { main.RefreshSystemCopyTarget(target.Id); }
                    catch (Exception refreshError)
                    { System.Diagnostics.Debug.WriteLine(refreshError); }
                }
            }
            _serverConflict = true;
            _saveAwaitingReadback = true;
            _saveError = "Копирование не подтверждено: " + ex.Message;
        }
        finally
        {
            _writeLock.Release();
            if (Interlocked.Decrement(ref _pendingWrites) == 0)
            {
                SetStatus(_saveError ?? "Система скопирована; выполняется сверка…", _saveError is not null);
                _reloadTimer.Start();
            }
        }
        if (saved && target.Id != _contractId)
        {
            try { main.RefreshSystemCopyTarget(target.Id); }
            catch (Exception ex) { SetStatus("Система скопирована; обновите список: " + ex.Message, true); }
        }
    }
}

internal sealed class SystemCopyDialog : Window
{
    private readonly TextBox _name = new() { MaxLength = 255 };
    private readonly ComboBox _targets = new() { DisplayMemberPath = nameof(DocRow.Title) };
    private sealed record Choice(DocRow Document,string Label);
    public DocRow? Target => _targets.SelectedItem is Choice choice ? choice.Document : _targets.SelectedItem as DocRow;
    public string NewName => _name.Text.Trim();
    internal SqlSystemCopyCommand.Basis? CheckedDestination { get; private set; }

    internal SystemCopyDialog(Window owner, string sourceName, string suggested,
        IReadOnlyList<DocRow> destinations, int sourceContractId,
        Func<DocRow,CancellationToken,Task<SqlSystemCopyCommand.Basis?>>? checkDestination = null, bool sourceIsSubsection = false)
    {
        Owner = owner;
        Title = "Копировать систему";
        Width = 560;
        MinWidth = 340;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        DynamicFormLayout.Apply(this);
        DynamicFormLayout.Field(_name);
        DynamicFormLayout.Field(_targets);
        var panel = new StackPanel();
        panel.Children.Add(WorkspaceWindowUi.Heading("Копирование системы"));
        panel.Children.Add(WorkspaceWindowUi.Hint("Источник: " + sourceName));
        panel.Children.Add(new TextBlock { Text = "Документ назначения", Margin = LayoutSpacing.Get("LayoutFormFieldCaptionGap") });
        var from = destinations.FirstOrDefault(d => d.Id == sourceContractId);
        var across = new CheckBox { Content = "Показать КП других объектов", IsChecked = false };
        if (checkDestination is not null && from is not null)
        {
            void Choices()
            {
                var choices = destinations.Where(d => !d.IsStage && (d.ObjectId == from.ObjectId || across.IsChecked == true))
                    .Select(d => new Choice(d,$"Объект №{d.ObjectId} · КП №{d.Id} · {d.Title}")).ToArray();
                _targets.DisplayMemberPath = nameof(Choice.Label);
                _targets.ItemsSource = choices;
                _targets.SelectedItem = choices.FirstOrDefault(d => d.Document.Id == sourceContractId);
            }
            if (destinations.Any(d => d.ObjectId != from.ObjectId)) panel.Children.Add(across);
            across.Checked += (_,_) => Choices();
            across.Unchecked += (_,_) => Choices();
            Choices();
        }
        else
        {
            _targets.ItemsSource = destinations;
            _targets.SelectedItem = from ?? destinations.FirstOrDefault();
        }
        panel.Children.Add(_targets);
        panel.Children.Add(new TextBlock { Text = "Название новой системы", Margin = LayoutSpacing.Get("LayoutFormFieldCaptionGap") });
        _name.Text = suggested;
        panel.Children.Add(_name);
        var hint = WorkspaceWindowUi.Hint(checkDestination is null
            ? "Копируются сметные позиции, комплектующие и подразделы. Закупки, выдача, КС и позиции вне сметы не переносятся."
            : "Копируются подразделы и комплектующие без распределения по этапам. Внешние ссылки м² останутся внутри копии.");
        if(sourceIsSubsection) hint.Text = "В текущем КП копия останется подразделом. В другом КП, в том числе другого объекта, она станет отдельной системой.";
        panel.Children.Add(hint);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Отмена", IsCancel = true, TabIndex = 3 };
        cancel.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogActionGap");
        var ok = new Button { Content = "Копировать", TabIndex = 2 };
        if (from?.IsStage == true) hint.Text = sourceIsSubsection
            ? "Выберите обычное КП. Подраздел станет отдельной системой; распределение исходного этапа не изменится."
            : "Выберите обычное КП. Копия не изменит распределение исходного этапа.";
        WorkspaceWindowUi.StyleButton(cancel);
        WorkspaceWindowUi.StyleButton(ok, primary: true);
        CancellationTokenSource? checking = null;
        void Validate() => ok.IsEnabled = Target is { } target && NewName.Length is >= 1 and <= 255 &&
            (checkDestination is null || target.Id == sourceContractId || CheckedDestination?.Destination?.Identity.ContractId == target.Id &&
             CheckedDestination?.Destination?.Identity.ObjectId == target.ObjectId &&
             (target.ObjectId == from?.ObjectId || across.IsChecked == true && CheckedDestination?.CrossObjects is not null));
        _name.TextChanged += (_, _) => Validate();
        _targets.SelectionChanged += async (_, _) =>
        {
            checking?.Cancel();
            checking = null;
            CheckedDestination = null;
            Validate();
            if (checkDestination is null) return;
            if (Target is not { } target || target.Id == sourceContractId)
            { hint.Text = sourceIsSubsection ? "Копия останется подразделом текущей системы." : "Копия останется в текущем КП."; return; }
            using var request = new CancellationTokenSource();
            checking = request;
            hint.Text = "Проверка источника и назначения…";
            try
            {
                var proof = await checkDestination(target,request.Token);
                if (request.IsCancellationRequested || !ReferenceEquals(Target,target)) return;
                CheckedDestination = proof;
                hint.Text = proof is null ? "Назначение недоступно. Выберите другое КП." :
                    $"В конец «{target.Title}» (№{target.Id}) будет добавлена {(sourceIsSubsection ? "отдельная система из подраздела" : "система")} без распределения по этапам. Строки м² из других разделов развернутся в новой системе.";
            }
            catch (Exception ex)
            {
                if (!request.IsCancellationRequested && ReferenceEquals(Target,target)) hint.Text = "Назначение недоступно: " + ex.Message;
            }
            finally
            {
                if (ReferenceEquals(checking,request)) { checking = null; Validate(); }
            }
        };
        Closed += (_,_) => { checking?.Cancel(); checking = null; };
        ok.Click += (_, _) =>
        {
            if (!ok.IsEnabled || Target is not { } target) return;
            if (checkDestination is not null && from is not null && target.ObjectId != from.ObjectId)
            {
                var proof = CheckedDestination;
                if (across.IsChecked != true || proof?.CrossObjects is not { } owners || proof.Destination is not { } to ||
                    !owners.Matches(proof.Owner,to.Identity) || owners.FromContract != from.Id || owners.FromObject != from.ObjectId ||
                    owners.ToContract != target.Id || owners.ToObject != target.ObjectId) return;
                if (MessageBox.Show(this,$"Скопировать {(sourceIsSubsection ? "подраздел как отдельную систему" : "систему")} «{sourceName}» из объекта №{from.ObjectId}, КП №{from.Id} «{from.Title}» " +
                    $"в объект №{target.ObjectId}, КП №{target.Id} «{target.Title}», под названием «{NewName}»? Исходное КП не изменится.",
                    "Копирование в другой объект",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes ||
                    !ReferenceEquals(Target,target) || !ReferenceEquals(CheckedDestination,proof)) return;
            }
            DialogResult = true;
        };
        buttons.Children.Add(cancel); buttons.Children.Add(ok);
        Content = DynamicFormLayout.WithFooter(panel, buttons);
        _targets.TabIndex = 0;
        _name.TabIndex = 1;
        Loaded += (_, _) => { _name.Focus(); _name.SelectAll(); };
        Validate();
    }
}
