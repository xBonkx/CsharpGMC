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
    public DocRow? Target => _targets.SelectedItem as DocRow;
    public string NewName => _name.Text.Trim();

    internal SystemCopyDialog(Window owner, string sourceName, string suggested,
        IReadOnlyList<DocRow> destinations, int sourceContractId)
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
        _targets.ItemsSource = destinations;
        _targets.SelectedItem = destinations.FirstOrDefault(d => d.Id == sourceContractId) ?? destinations.FirstOrDefault();
        panel.Children.Add(_targets);
        panel.Children.Add(new TextBlock { Text = "Название новой системы", Margin = LayoutSpacing.Get("LayoutFormFieldCaptionGap") });
        _name.Text = suggested;
        panel.Children.Add(_name);
        panel.Children.Add(WorkspaceWindowUi.Hint("Копируются сметные позиции, комплектующие и подразделы. Закупки, выдача, КС и позиции вне сметы не переносятся."));
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Отмена", IsCancel = true, TabIndex = 3 };
        cancel.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogActionGap");
        var ok = new Button { Content = "Копировать", TabIndex = 2 };
        WorkspaceWindowUi.StyleButton(cancel);
        WorkspaceWindowUi.StyleButton(ok, primary: true);
        void Validate() => ok.IsEnabled = Target is not null && NewName.Length is >= 1 and <= 255;
        _name.TextChanged += (_, _) => Validate();
        _targets.SelectionChanged += (_, _) => Validate();
        ok.Click += (_, _) => { if (ok.IsEnabled) DialogResult = true; };
        buttons.Children.Add(cancel); buttons.Children.Add(ok);
        Content = DynamicFormLayout.WithFooter(panel, buttons);
        _targets.TabIndex = 0;
        _name.TabIndex = 1;
        Loaded += (_, _) => { _name.Focus(); _name.SelectAll(); };
        Validate();
    }
}
