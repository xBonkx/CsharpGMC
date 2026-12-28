using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using GmcSmeta.Core;

namespace GmcSmeta.App;

/// <summary>Mouse selection stays native; typing or a double click starts the guarded cell editor.</summary>
internal static class GridEditInteraction
{
    internal static void Install()
    {
        EventManager.RegisterClassHandler(typeof(DataGridCell), CommandManager.PreviewCanExecuteEvent,
            new CanExecuteRoutedEventHandler(KeepSingleClickSelection));
        EventManager.RegisterClassHandler(typeof(DataGrid), Mouse.PreviewMouseDownEvent,
            new MouseButtonEventHandler(BeginOnDoubleClick));
        EventManager.RegisterClassHandler(typeof(DataGrid), TextCompositionManager.PreviewTextInputEvent,
            new TextCompositionEventHandler(BeginOnTyping));
        EventManager.RegisterClassHandler(typeof(DataGrid), Keyboard.PreviewKeyDownEvent,
            new KeyEventHandler(PasteIntoFinancialCell));
    }

    // Test-only, synchronous observation of one actual routed gesture. This
    // is deliberately independent of the file-backed StartupTrace: no I/O,
    // posts, per-event allocation or stopwatch when no observer is installed.
    [ThreadStatic] private static InputPhaseObservation? _inputPhaseObservation;

    internal static IDisposable ObserveInputPhases(DataGrid grid,Action<string,double> record)
    {
        grid.Dispatcher.VerifyAccess();
        if(_inputPhaseObservation is not null)throw new InvalidOperationException("Input phase observation is already active.");
        return _inputPhaseObservation=new InputPhaseObservation(grid,record);
    }

    private sealed class InputPhaseObservation(DataGrid grid,Action<string,double> record):IDisposable
    {
        internal DataGrid Grid=>grid;
        internal void Record(string phase,double milliseconds)
        {
            if(!ReferenceEquals(_inputPhaseObservation,this))return;
            // Never make an optional observer a condition of successful editing.
            try{record(phase,milliseconds);}catch(Exception){ }
        }
        public void Dispose()
        {
            if(ReferenceEquals(_inputPhaseObservation,this))_inputPhaseObservation=null;
        }
    }

    private sealed class InputPhaseTiming(InputPhaseObservation observation,string phase):IDisposable
    {
        private readonly long started=Stopwatch.GetTimestamp();
        private bool disposed;
        public void Dispose()
        {
            if(disposed)return;
            disposed=true;
            observation.Record(phase,Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    private static InputPhaseObservation? InputObservation(DataGrid grid)=>
        _inputPhaseObservation is {} observation&&ReferenceEquals(observation.Grid,grid)?observation:null;

    internal static IDisposable? MeasureInputPhase(DataGrid grid,string phase)
    {
        var observed=InputObservation(grid) is {} observation?new InputPhaseTiming(observation,phase):null;
        if(!StartupTrace.LiveInputEnabled || StartupTrace.LiveSequence==0 && phase=="kp_viewport_layout_updated")return observed;
        var live=CellInputPhase(grid,phase) is {} marker?StartupTrace.LiveMeasure(marker):null;
        return Pair(observed,live);
    }

    // Row presentation is called synchronously within this measured Enter.
    // Record nested work on the observed EstimateGrid's dispatcher; a row
    // model does not itself know the grid. No observer means no clock/scope.
    internal static IDisposable? MeasureEstimateRowInputPhase(string phase)
    {
        var observed=_inputPhaseObservation is {Grid.Name:"EstimateGrid"} observation?new InputPhaseTiming(observation,phase):null;
        return StartupTrace.LiveSequence==0?observed:Pair(observed,StartupTrace.LiveMeasure("ui_input_EstimateGrid_"+phase));
    }

    private sealed class LiveGesture
    {
        internal object? Item;
        internal DataGridColumn? Column;
        internal long Sequence;
        internal bool Committed;
    }
    private static readonly ConditionalWeakTable<DataGrid,LiveGesture> LiveGestures=new();
    private static IDisposable? Pair(IDisposable? first,IDisposable? second)=>
        first is null?second:second is null?first:new PairedCommitTiming(first,second);

    private static void ApplyInputTemplate(DataGrid grid,ContentPresenter presenter,string applied,string current)
    {
        var observation=InputObservation(grid);
        if(observation is null){presenter.ApplyTemplate();return;}
        var started=Stopwatch.GetTimestamp();
        bool changed=presenter.ApplyTemplate();
        observation.Record(changed?applied:current,Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    // Only fixed table/phase names are recorded. With no opt-in trace directory
    // this does not allocate or log, even during rapid ordinary input.
    private static string? CellInputPhase(DataGrid? grid, string phase) => (StartupTrace.Enabled || StartupTrace.LiveInputEnabled) &&
        grid?.Name is ("EstimateGrid" or "MaterialsGrid" or "SummaryGrid" or "TotalsGrid" or "ActGrid")
        ? $"ui_input_{grid.Name}_{phase}" : null;

    internal static IDisposable? MeasureCellCommit(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if(e.EditAction!=DataGridEditAction.Commit||sender is not DataGrid grid)return null;
        // Observe the actual application CellEditEnding callback in the same
        // buffered native Enter sample, even with the CSV trace disabled.
        IDisposable? bound=null;
        if(StartupTrace.LiveInputEnabled && CellInputPhase(grid,"commit") is not null)
        {
            var gesture=LiveGestures.GetValue(grid,_=>new LiveGesture());
            if(gesture.Sequence==0 || gesture.Committed || !ReferenceEquals(gesture.Item,e.Row.Item) || !ReferenceEquals(gesture.Column,e.Column))
            {
                gesture.Item=e.Row.Item;
                gesture.Column=e.Column;
                gesture.Sequence=StartupTrace.NewLiveSequence();
            }
            gesture.Committed=true;
            bound=StartupTrace.BindLiveOperation(gesture.Sequence);
        }
        var buffered=MeasureInputPhase(grid,"cell_commit_total");
        var traced=StartupTrace.Enabled && CellInputPhase(grid,"commit") is {} phase?StartupTrace.MeasureElapsed(phase):null;
        return Pair(Pair(buffered,traced),bound);
    }

    private sealed class PairedCommitTiming(IDisposable buffered,IDisposable traced):IDisposable
    {
        public void Dispose()
        {
            // Buffered duration excludes the synchronous diagnostic CSV write.
            buffered.Dispose();traced.Dispose();
        }
    }

    private static void TraceCellInput(DataGrid? grid, string phase)
    {
        if (CellInputPhase(grid, phase) is not {} marker) return;
        StartupTrace.Mark(marker);
        if (!StartupTrace.LiveInputEnabled || grid is null) return;
        var gesture=LiveGestures.GetValue(grid,_=>new LiveGesture());
        if(phase=="enter")
        {
            gesture.Item=grid.CurrentCell.Item;
            gesture.Column=grid.CurrentCell.Column;
            gesture.Sequence=StartupTrace.NewLiveSequence();
            gesture.Committed=false;
        }
        StartupTrace.LiveMark(marker,gesture.Sequence);
    }

    private static void PasteIntoFinancialCell(object sender, KeyEventArgs e)
    {
        if (!e.Handled && sender is DataGrid waiting && e.Key is (Key.Back or Key.Enter or Key.Escape) &&
            EstimateView.HandleWaitingKey(waiting,e.Key))
        {
            TraceCellInput(waiting,"waiting_key_handled");
            e.Handled=true;
            return;
        }
        if ((StartupTrace.Enabled || StartupTrace.LiveInputEnabled) && e.Key is (Key.Enter or Key.Return) && sender is DataGrid entered &&
            EditingCellContent(entered) is not null)
            TraceCellInput(entered, "enter");
        if (e.Handled || e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control ||
            sender is not DataGrid grid || grid.Name is not ("MaterialsGrid" or "SummaryGrid") ||
            !grid.IsEnabled || grid.IsReadOnly ||
            e.OriginalSource is not DependencyObject source || IsEditorInput(source)) return;

        // A focused text editor handles its own paste. Only bridge the gap
        // while the active cell is editing but its inner editor lacks focus.
        var cell = source as DataGridCell ?? Ancestor<DataGridCell>(source);
        if (cell is not { IsEditing: true, IsEnabled: true, IsReadOnly: false } ||
            Ancestor<DataGrid>(cell) != grid ||
            grid.CurrentCell is not { IsValid: true, Column: { IsReadOnly: false } column } current ||
            cell.Column != column || !ReferenceEquals(cell.DataContext, current.Item)) return;

        if (TryPasteInEditingCell(grid)) e.Handled = true;
    }

    // PreparingCellForEdit normally sees a not-yet-loaded editor, while
    // BeginOnTyping focuses that very same editor synchronously immediately
    // after native BeginEdit returns. Keep its original guarded retry only
    // until the exact routed typing gesture has proved successful focus.
    [ThreadStatic] private static TypingFocusGesture? _typingFocusGesture;
    private sealed class TypingFocusGesture:IDisposable
    {
        private readonly TypingFocusGesture? previous;
        private readonly DataGrid grid;
        private readonly DataGridRow row;
        private readonly DataGridCell cell;
        private readonly DataGridColumn column;
        private readonly object item;
        private readonly object? source;
        private Action? retry;
        private FrameworkElement? retryElement;
        private TextBox? retryEditor;
        private bool beginning=true,completed;

        internal TypingFocusGesture(DataGrid grid,DataGridRow row,DataGridCell cell,DataGridColumn column,object item,object? source)
        {
            this.grid=grid;this.row=row;this.cell=cell;this.column=column;this.item=item;this.source=source;
            previous=_typingFocusGesture;_typingFocusGesture=this;
        }
        internal void NativeBeginFinished()=>beginning=false;
        internal bool TryDefer(DataGrid owner,DataGridRow mounted,DataGridColumn target,FrameworkElement element,
            object? items,TextBox? pinned,Action attempt)
        {
            // Do not defer another editor's retry, even if a callback begins
            // a value-equal replacement edit during native preparation.
            if(!beginning || retry is not null || !ReferenceEquals(grid,owner) || !ReferenceEquals(row,mounted) ||
                !ReferenceEquals(column,target) || !ReferenceEquals(source,items) || !ReferenceEquals(grid.ItemsSource,source) ||
                !ReferenceEquals(row.Item,item) || !ReferenceEquals(grid.CurrentCell.Item,item) || grid.CurrentCell.Column!=column ||
                !ReferenceEquals(Ancestor<DataGridCell>(element),cell))return false;
            retry=attempt;retryElement=element;retryEditor=pinned;
            InputObservation(grid)?.Record("prepare_focus_retry_deferred",0);
            return true;
        }
        internal void Complete(FrameworkElement element,TextBox editor)
        {
            // The caller has just rechecked the actual focused editor after
            // routed character insertion. A different pinned editor or
            // replacement element must leave the original retry intact.
            if(!completed && ReferenceEquals(retryElement,element) && (retryEditor is null || ReferenceEquals(retryEditor,editor)))
            {
                completed=true;
                // The old Loaded retry marked this exact ready editor. Emit
                // the same diagnostic at the real successful typing edge.
                TraceCellInput(grid,"editor_ready");
            }
        }
        public void Dispose()
        {
            if(ReferenceEquals(_typingFocusGesture,this))_typingFocusGesture=previous;
            if(retry is not {} pending)return;
            retry=null;
            if(completed)InputObservation(grid)?.Record("prepare_focus_retry_suppressed",0);
            else QueueFocusRetry(grid,pending);
        }
    }

    private static void QueueFocusRetry(DataGrid grid,Action retry)
    {
        InputObservation(grid)?.Record("prepare_focus_retry_queued",0);
        grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,retry);
    }

    private static void BeginOnTyping(object sender, TextCompositionEventArgs e)
    {
        if (sender is not DataGrid grid || grid.IsReadOnly || !grid.IsEnabled || !grid.IsKeyboardFocusWithin || string.IsNullOrEmpty(e.Text)) return;
        // Already inside an editor (including the preview forwarded below): leave
        // composition to WPF without polling modifiers or looking up CurrentCell.
        var cell = PassiveCell(e.OriginalSource as DependencyObject);
        if (cell is null) return;
        var modifiers = Keyboard.Modifiers;
        InputObservation(grid)?.Record("typing_modifier_snapshot",0);
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0 ||
            grid.CurrentCell is not { IsValid: true, Column: { IsReadOnly: false } column } current) return;
        if (column is not DataGridTextColumn && grid.Name is not ("EstimateGrid" or "SummaryGrid" or "MaterialsGrid" or "ActGrid" or "BuyGrid") &&
            !IsTotalsArticleCell(grid, column)) return;
        // The procurement status is a choice editor, not a text input.
        if (grid.Name == "BuyGrid" && column.Header?.ToString() == "Статус ▾") return;
        // Only the focused current cell may start an edit, not a header or nested grid.
        if (cell.IsReadOnly || !cell.IsEnabled || Ancestor<DataGrid>(cell) != grid ||
            cell.Column != column || !ReferenceEquals(cell.DataContext, current.Item) ||
            Ancestor<DataGridRow>(cell) is not {} mountedRow) return;
        // Reuse the native row/lock/revision guards and the existing edit transaction.
        // Template editors need the typing event for formula/selection policy; native
        // text columns must not consume the same character a second time.
        using var typingTotal=MeasureInputPhase(grid,"typing_total");
        var itemsSource = grid.ItemsSource;
        bool SameCell() => grid.IsEnabled && !grid.IsReadOnly && grid.IsKeyboardFocusWithin &&
            column is { IsReadOnly: false, Visibility: Visibility.Visible } &&
            cell is { IsEnabled: true, IsReadOnly: false } && cell.Column == column &&
            Ancestor<DataGrid>(cell) == grid && ReferenceEquals(cell.DataContext, current.Item) &&
            ReferenceEquals(grid.ItemsSource, itemsSource) &&
            ReferenceEquals(grid.CurrentCell.Item, current.Item) && grid.CurrentCell.Column == column;
        var wasEditing = cell.IsEditing;
        if (!wasEditing && EstimateView.AppendWaitingText(grid, cell, e.Text))
        {
            e.Handled = true;
            return;
        }
        if (!wasEditing) TraceCellInput(grid, "next_input");
        using var focusGesture=wasEditing?null:new TypingFocusGesture(grid,mountedRow,cell,column,current.Item,itemsSource);
        bool began;
        using(MeasureInputPhase(grid,"typing_native_begin"))
            began = wasEditing || (column is DataGridTemplateColumn ? grid.BeginEdit(e) : grid.BeginEdit());
        focusGesture?.NativeBeginFinished();
        FrameworkElement content;
        using(MeasureInputPhase(grid,"typing_content_owner"))
        {
            if (!SameCell())
            {
                e.Handled = true;
                return;
            }
            if (!began)
            {
                if (!wasEditing && !cell.IsEditing && Ancestor<EstimateView>(grid) is {} view &&
                    view.BeginWaitingText(grid, cell, e.Text)) e.Handled = true;
                return;
            }
            if (EditingCellContent(grid,mountedRow,cell) is not { } candidate) return;
            content=candidate;
        }
        if (content is ContentPresenter presenter)
            ApplyInputTemplate(grid,presenter,"typing_template_applied","typing_template_current");
        TextBox? found;
        using(MeasureInputPhase(grid,"typing_find_editor"))
        {
            if (!SameCell() || !ReferenceEquals(EditingCellContent(grid,mountedRow,cell), content))
            {
                e.Handled = true;
                return;
            }
            found=FindTextEditor(content);
        }
        if (found is not {} editor) return;
        bool SameEditor() => SameCell() &&
            editor is { IsVisible: true, IsEnabled: true, IsReadOnly: false } &&
            ReferenceEquals(EditingCellContent(grid,mountedRow,cell), content) &&
            ReferenceEquals(FindTextEditor(content), editor);
        // From here the first character belongs to this editor. A routed
        // callback changing ownership must not send it to the replacement.
        e.Handled = true;
        if (!SameEditor()) return;
        var selectAll = !wasEditing || !editor.IsKeyboardFocusWithin;
        using(MeasureInputPhase(grid,editor.IsKeyboardFocusWithin?"typing_focus_already":"typing_focus"))
        {
            // PreparingCellForEdit may already have focused this exact editor.
            // Do not request focus a second time; all ownership checks after
            // a real focus callback remain exactly as before.
            if (!(editor.IsKeyboardFocusWithin || editor.Focus()) || !editor.IsKeyboardFocusWithin || !SameEditor()) return;
        }
        using(MeasureInputPhase(grid,"typing_select"))
        {
            if (selectAll) editor.SelectAll();
            if (!editor.IsKeyboardFocusWithin || !SameEditor()) return;
        }
        TextCompositionEventArgs forwarded;
        using(MeasureInputPhase(grid,"typing_forward"))
        {
            forwarded = new TextCompositionEventArgs(e.Device, e.TextComposition)
                { RoutedEvent = TextCompositionManager.PreviewTextInputEvent };
            editor.RaiseEvent(forwarded);
        }
        using(MeasureInputPhase(grid,"typing_insert"))
        {
            if (!forwarded.Handled && editor.IsKeyboardFocusWithin && SameEditor())
            {
                var start = editor.SelectionStart;
                editor.SelectedText = e.Text;
                if (editor.IsKeyboardFocusWithin && SameEditor())
                {
                    editor.CaretIndex = start + e.Text.Length;
                    if (editor.IsKeyboardFocusWithin && SameEditor())focusGesture?.Complete(content,editor);
                }
            }
            else if(forwarded.Handled && editor.IsKeyboardFocusWithin && SameEditor())
                focusGesture?.Complete(content,editor);
        }
    }

    private static bool IsTotalsArticleCell(DataGrid grid, DataGridColumn column) =>
        grid.Name == "TotalsGrid" && column.SortMemberPath is "cost" or "sell";

    // A selected, focused WPF cell can request BeginEdit(mouseArgs) even on the
    // second click of a rapid Shift range selection. Reject the edit command,
    // not the mouse event; WPF still extends/toggles the actual selection.
    private static void KeepSingleClickSelection(object sender, CanExecuteRoutedEventArgs e)
    {
        if (sender is not DataGridCell cell || !ReferenceEquals(e.OriginalSource, cell) ||
            e.Command != DataGrid.BeginEditCommand || e.Parameter is not MouseButtonEventArgs
                { ChangedButton: MouseButton.Left } mouse ||
            (mouse.ClickCount != 1 && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == 0) ||
            cell.Column is DataGridCheckBoxColumn or DataGridComboBoxColumn) return;
        e.CanExecute = false;
        e.Handled = true;
    }

    private static void BeginOnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid grid || grid.IsReadOnly || !grid.IsEnabled ||
            e.ChangedButton != MouseButton.Left || e.ClickCount != 2 || Keyboard.Modifiers != ModifierKeys.None)
            return;
        var cell = PassiveCell(e.OriginalSource as DependencyObject);
        if (cell is null || cell.IsEditing || cell.IsReadOnly || !cell.IsEnabled ||
            Ancestor<DataGrid>(cell) != grid || Ancestor<DataGridRow>(cell) is not { } row ||
            cell.Column is not { IsReadOnly: false } column) return;
        // Focus and CurrentCell callbacks can republish the grid with reused
        // row objects. A click belongs to its original projection and cell.
        var item = row.Item;
        var itemsSource = grid.ItemsSource;
        bool SameTarget() => grid.IsEnabled && !grid.IsReadOnly &&
            column is { IsReadOnly: false, Visibility: Visibility.Visible } &&
            cell is { IsEnabled: true, IsReadOnly: false } && cell.Column == column &&
            ReferenceEquals(grid.ItemsSource, itemsSource) &&
            ReferenceEquals(row.Item, item) && ReferenceEquals(cell.DataContext, item) &&
            Ancestor<DataGrid>(cell) == grid && Ancestor<DataGridRow>(cell) == row;
        bool SameCurrent() => ReferenceEquals(row.Item, grid.CurrentCell.Item) && grid.CurrentCell.Column == column;
        var focused = cell.IsKeyboardFocusWithin || cell.Focus();
        if (!SameTarget()) { e.Handled = true; return; }
        if (!focused) return;
        grid.CurrentCell = new DataGridCellInfo(item, column);
        if (!SameTarget() || !SameCurrent()) { e.Handled = true; return; }
        // Native BeginningEdit still owns the readonly/lock/receipt guards.
        // Consume this edit gesture even when the owner refuses it, so WPF
        // does not request the same edit again from the bubbling mouse event.
        e.Handled = true;
        if (!cell.IsEditing) grid.BeginEdit(e);
    }

    private static DataGridCell? PassiveCell(DependencyObject? node)
    {
        for (; node is not null; node = Parent(node))
        {
            if (node is DataGrid || IsInteractiveCellPart(node)) break;
            if (node is DataGridCell cell) return cell;
        }
        return null;
    }

    // A control embedded in a cell owns its gesture, unlike passive cell content.
    internal static bool IsInteractiveCellPart(DependencyObject node) =>
        node is ButtonBase or TextBoxBase or Selector or Thumb or PasswordBox or ScrollBar;

    internal static void FocusTextEditor(DataGrid grid, DataGridPreparingCellForEditEventArgs e, bool trackAcceptedEditor = false)
    {
        using var focusTotal=MeasureInputPhase(grid,"prepare_focus_total");
        var row = e.Row;
        var item = row.Item;
        var column = e.Column;
        var element = e.EditingElement;
        var itemsSource = grid.ItemsSource;
        if(trackAcceptedEditor)TrackNativeEditor(grid,row,column,element);
        else if(Ancestor<DataGridCell>(element) is {} cell)LiveNativeEditors(grid)?.Remove(cell);
        TextBox? pinnedEditor = null;
        var ownershipLost = false;
        bool OwnsSelection() => grid.IsEnabled && !grid.IsReadOnly &&
            column is { IsReadOnly: false, Visibility: Visibility.Visible } &&
            ReferenceEquals(grid.ItemsSource, itemsSource) &&
            ReferenceEquals(grid.CurrentCell.Item, item) && grid.CurrentCell.Column == column &&
            ReferenceEquals(row.Item, item);
        bool OwnsEdit() => OwnsSelection() &&
            Ancestor<DataGridCell>(element) is { IsEditing: true, IsEnabled: true, IsReadOnly: false } cell &&
            cell.Column == column && Ancestor<DataGrid>(cell) == grid &&
            ReferenceEquals(EditingCellContent(grid,row,cell), element);
        // Retry only while the same edit is realizing its template. Focus,
        // like template creation, can synchronously replace its owner.
        bool FocusCurrentEditor(bool retry = false)
        {
            using var focusAttempt=MeasureInputPhase(grid,retry?"prepare_focus_retry":"prepare_focus_attempt");
            if (!OwnsSelection()) { ownershipLost = true; return false; }
            if (!grid.IsLoaded || !grid.IsKeyboardFocusWithin || !OwnsEdit()) return false;
            if (element is ContentPresenter presenter)
                ApplyInputTemplate(grid,presenter,"prepare_template_applied","prepare_template_current");
            TextBox? found;
            using(MeasureInputPhase(grid,"prepare_find_editor"))
            {
                if (!OwnsEdit() || !grid.IsKeyboardFocusWithin) { ownershipLost = true; return false; }
                found=FindTextEditor(element);
            }
            if(found is not {} editor)return false;
            if (pinnedEditor is not null && !ReferenceEquals(pinnedEditor, editor))
            { ownershipLost = true; return false; }
            pinnedEditor = editor;
            if (editor is not { IsLoaded: true, IsEnabled: true, IsVisible: true, IsReadOnly: false })
                return false;
            // Do not reselect the first character if typing already focused it.
            if (retry && editor.IsKeyboardFocusWithin)
            {
                TraceCellInput(grid, "editor_ready");
                return true;
            }
            bool focused;
            using(MeasureInputPhase(grid,editor.IsKeyboardFocusWithin?"prepare_focus_already":"prepare_focus"))
            {
                focused = editor.IsKeyboardFocusWithin || editor.Focus();
                if (!OwnsEdit() || !ReferenceEquals(FindTextEditor(element), editor) ||
                    !grid.IsKeyboardFocusWithin || (focused && !editor.IsKeyboardFocusWithin))
                { ownershipLost = true; return false; }
            }
            if (!focused || !editor.IsKeyboardFocusWithin ||
                editor is not { IsLoaded: true, IsEnabled: true, IsVisible: true, IsReadOnly: false })
                return false;
            // Do not replace the first character or the '=' formula trigger.
            if (e.EditingEventArgs is not TextCompositionEventArgs) editor.SelectAll();
            if ((StartupTrace.Enabled || StartupTrace.LiveInputEnabled) && OwnsEdit() && editor.IsKeyboardFocusWithin)
                TraceCellInput(grid, "editor_ready");
            return true;
        }

        if (FocusCurrentEditor()) return;
        if (ownershipLost) return;
        var retry=new Action(() =>
        {
            FocusCurrentEditor(retry: true);
        });
        if(_typingFocusGesture?.TryDefer(grid,row,column,element,itemsSource,pinnedEditor,retry)==true)return;
        QueueFocusRetry(grid,retry);
    }

    /// <summary>
    /// An active template editor owns paste even in the small interval before
    /// keyboard focus is transferred from the DataGridCell to its TextBox.
    /// Never reinterpret this Ctrl+V as a structural row insert.
    /// </summary>
    internal static bool TryPasteInEditingCell(DataGrid grid)
    {
        var current = grid.CurrentCell;
        var source = grid.ItemsSource;
        if (ActiveEditorContent(grid) is not { } element) return false;

        if (element is ContentPresenter presenter) presenter.ApplyTemplate();
        if (FindTextEditor(element) is not { } editor) return true;
        bool SameEditor() => grid.IsEnabled && !grid.IsReadOnly &&
            current.Column is { IsReadOnly: false, Visibility: Visibility.Visible } &&
            editor is { IsLoaded: true, IsVisible: true, IsEnabled: true, IsReadOnly: false } &&
            ReferenceEquals(grid.ItemsSource, source) &&
            ReferenceEquals(grid.CurrentCell.Item, current.Item) &&
            ReferenceEquals(grid.CurrentCell.Column, current.Column) &&
            ReferenceEquals(EditingCellContent(grid), element) &&
            ReferenceEquals(FindTextEditor(element), editor);
        // Focusing and CanExecute raise routed events that can replace the cell.
        // Consume the shortcut even then; never fall back to inserting grid rows.
        if (SameEditor() && editor.Focus() && editor.IsKeyboardFocusWithin && SameEditor() &&
            ApplicationCommands.Paste.CanExecute(null, editor) && editor.IsKeyboardFocusWithin && SameEditor())
            ApplicationCommands.Paste.Execute(null, editor);
        return true;
    }

    // Commit the cell first, then its row, exactly as WPF command handlers
    // previously did. A failed cell validation must never commit the row.
    // The caller still owns document/revision/selection guards and SQL writes.
    internal static bool TryCommitEditor(DataGrid grid)
    {
        var itemsSource = grid.ItemsSource;
        var cell = grid.CurrentCell;
        var editView = grid.Items as System.ComponentModel.IEditableCollectionView;
        object? PendingItem() => editView?.CurrentAddItem ?? editView?.CurrentEditItem;
        var owner = PendingItem();

        // Both commits raise synchronous handlers. Never commit a replacement
        // row or let a command continue on a different projection.
        bool SameTarget() =>
            ReferenceEquals(grid.ItemsSource, itemsSource) &&
            ReferenceEquals(grid.CurrentCell.Item, cell.Item) &&
            ReferenceEquals(grid.CurrentCell.Column, cell.Column) &&
            (PendingItem() is not { } pending || ReferenceEquals(pending, owner));

        return grid.CommitEdit(DataGridEditingUnit.Cell, true) && SameTarget() &&
            grid.CommitEdit(DataGridEditingUnit.Row, true) && SameTarget();
    }

    private sealed class DiscardedTabText(string value)
    {
        internal readonly string Value = value;
        internal bool Restoring = true;
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextBox, DiscardedTabText> DiscardedTabTexts = new();

    // Amount fields commit through their own LostFocus handler, not a grid writer.
    internal static void AdvanceTextFieldOnEnter(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (sender is TextBox box) box.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
    }

    internal static bool TryDiscardTabText(TextBox box, string value, Func<bool> ownerCurrent)
    {
        if (!ownerCurrent() || !box.IsKeyboardFocusWithin || box.IsReadOnly || !box.IsEnabled) return false;
        var discard = new DiscardedTabText(value);
        ClearDiscardedTabText(box);
        DiscardedTabTexts.Add(box, discard);
        box.GotKeyboardFocus += DiscardedTabTextRefocused;
        box.TextChanged += DiscardedTabTextChanged;
        try
        {
            box.SetCurrentValue(TextBox.TextProperty, value);
            return ownerCurrent() && box.Text == value;
        }
        finally { discard.Restoring = false; }
    }

    // LostFocus may occur after the old native preview was withdrawn. Consume
    // just the restored value once; any later changed input is a real edit.
    internal static bool ConsumeDiscardedTabText(TextBox box)
    {
        if (!DiscardedTabTexts.TryGetValue(box, out var discard)) return false;
        ClearDiscardedTabText(box);
        return discard.Restoring || box.Text == discard.Value;
    }

    private static void ClearDiscardedTabText(TextBox box)
    {
        if (!DiscardedTabTexts.Remove(box)) return;
        box.GotKeyboardFocus -= DiscardedTabTextRefocused;
        box.TextChanged -= DiscardedTabTextChanged;
    }
    private static void DiscardedTabTextRefocused(object sender, KeyboardFocusChangedEventArgs e) =>
        ClearDiscardedTabText((TextBox)sender);
    private static void DiscardedTabTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox box && DiscardedTabTexts.TryGetValue(box, out var discard) && !discard.Restoring)
            ClearDiscardedTabText(box);
    }

    // Navigation discards only the editor that still belongs to this realized
    // cell. Never call CommitEdit(Cell), even to clear a rejected validation.
    // The cell writer runs on CellEditEnding; an idle row is bookkeeping only.
    internal static bool TryCancelTabEditor(DataGrid grid, Func<bool> ownerCurrent,
        Action<FrameworkElement>? restoreLocal = null)
    {
        var source = grid.ItemsSource;
        var item = grid.CurrentCell;
        var editor = EditingCellContent(grid);
        var items = grid.Items as System.ComponentModel.IEditableCollectionView;
        var row = items?.CurrentEditItem;
        bool SameContext() => ownerCurrent() && grid.IsLoaded && grid.IsVisible &&
            ReferenceEquals(grid.ItemsSource, source) && ReferenceEquals(grid.Items, items) &&
            ReferenceEquals(grid.CurrentCell.Item, item.Item) && ReferenceEquals(grid.CurrentCell.Column, item.Column) &&
            items?.IsAddingNew != true && (items?.IsEditingItem != true || ReferenceEquals(items.CurrentEditItem, row));
        if (editor is null) return SameContext() && FinishIdleRowEdit(grid, SameContext);
        // The live editor already identifies its containers. Recheck them after each
        // callback without asking the grid to find a row by item on every check.
        var cell = Ancestor<DataGridCell>(editor);
        var mounted = cell is null ? null : Ancestor<DataGridRow>(cell);
        bool SameEditor() => SameContext() && (mounted is null
            ? ReferenceEquals(EditingCellContent(grid), editor)
            : ReferenceEquals(EditingCellContent(grid, mounted, cell), editor));
        if (!SameEditor()) return false;
        if (restoreLocal is not null)
        {
            restoreLocal(editor);
            if (!SameEditor()) return false;
        }
        // Clear the unsent target before WPF moves keyboard focus. A TwoWay
        // LostFocus binding must not put the discarded string back into the row.
        FindTextEditor(editor)?.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
        if (!SameEditor() || !grid.CancelEdit(DataGridEditingUnit.Cell) || !SameContext() ||
            EditingCellContent(grid) is not null) return false;
        return FinishIdleRowEdit(grid, SameContext);
    }

    // The application original belongs to a realized editor generation, not
    // to the grid's mutable CurrentCell. Both cost tabs use the same pin.
    internal sealed class EditorOrigins<T> where T : class
    {
        private sealed record Origin(T Context, object Row, DataGridColumn Column, FrameworkElement Element);
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextBox, Origin> _origins = new();

        internal void Remember(T? context, object? row, DataGridColumn? column, DataGridPreparingCellForEditEventArgs e)
        {
            if (FindTextEditor(e.EditingElement) is not {} editor || !ReferenceEquals(editor.DataContext,e.Row.Item)) return;
            _origins.Remove(editor);
            if (context is not null && row is not null && column is not null && ReferenceEquals(row,e.Row.Item) && ReferenceEquals(column,e.Column))
                _origins.Add(editor,new(context,row,column,e.EditingElement));
        }

        private T? Original(object row,DataGridColumn column,FrameworkElement element,TextBox? editor) =>
            editor is not null && _origins.TryGetValue(editor,out var origin) && ReferenceEquals(origin.Element,element) &&
            ReferenceEquals(origin.Row,row) && ReferenceEquals(origin.Row,editor.DataContext) &&
            ReferenceEquals(origin.Column,column) ? origin.Context : null;

        internal T? Original(DataGridCellEditEndingEventArgs e, TextBox? editor) => Original(e.Row.Item,e.Column,e.EditingElement,editor);

        // Diagnostic inspection of the exact current editor, without a new edit event.
        internal T? Current(DataGrid grid,FrameworkElement element,TextBox? editor) =>
            grid.CurrentCell is {IsValid:true,Column:{ } column} cell &&
            ReferenceEquals(EditingCellContent(grid),element) && ReferenceEquals(FindTextEditor(element),editor)
                ? Original(cell.Item,column,element,editor) : null;

        // A mismatched recycled origin cannot become a legacy edit merely
        // because it lost the exact row/column pin.
        internal bool Contains(TextBox? editor) => editor is not null && _origins.TryGetValue(editor,out _);
    }

    // Native WPF can raise CellEditEnding again for the same editor after
    // its application FIFO ticket was accepted but before it leaves the
    // editing template. Keep that exact editor generation separate from SQL
    // receipt state and from the next row/column's unsubmitted input.
    private sealed class NativeEditor(DataGrid grid,DataGridRow row,DataGridCell cell,DataGridColumn column,FrameworkElement element)
    {
        internal readonly object Item=row.Item;
        internal readonly object? Source=grid.ItemsSource;
        internal readonly DataGridRow Row=row;
        internal readonly DataGridCell Cell=cell;
        internal readonly DataGridColumn Column=column;
        internal readonly FrameworkElement Element=element;
        internal TextBox? AcceptedBox;
        internal string? AcceptedText;
        internal bool Mounted(DataGrid owner)=>Cell.IsEditing && ReferenceEquals(Source,owner.ItemsSource) &&
            ReferenceEquals(Row.Item,Item) && ReferenceEquals(owner.ItemContainerGenerator.ItemFromContainer(Row),Item) &&
            ReferenceEquals(Cell.DataContext,Item) && ReferenceEquals(Cell.Column,Column) &&
            ReferenceEquals(Ancestor<DataGrid>(Cell),owner) && ReferenceEquals(Ancestor<DataGridRow>(Cell),Row) &&
            ReferenceEquals(Ancestor<DataGridCell>(Element),Cell);
        internal bool Accepted=>AcceptedBox is {} box && ReferenceEquals(Column.GetCellContent(Row),Element) &&
            ReferenceEquals(FindTextEditor(Element),box) && box.Text==AcceptedText;
    }

    // Only the normally realized editing cells are tracked. Prune at edit
    // activation or a layout check; never walk the entire virtualized grid.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DataGrid,Dictionary<DataGridCell,NativeEditor>> NativeEditors=new();
    private static Dictionary<DataGridCell,NativeEditor>? LiveNativeEditors(DataGrid grid)
    {
        if(!NativeEditors.TryGetValue(grid,out var editors))return null;
        foreach(var (cell,edit) in editors)
            if(!edit.Mounted(grid))editors.Remove(cell);
        return editors;
    }

    private static NativeEditor? TrackNativeEditor(DataGrid grid,DataGridRow row,DataGridColumn column,FrameworkElement element)
    {
        if(Ancestor<DataGridCell>(element) is not {} cell)return null;
        var ticket=new NativeEditor(grid,row,cell,column,element);
        if(!ticket.Mounted(grid))return null;
        var editors=LiveNativeEditors(grid)??NativeEditors.GetValue(grid,static _=>new());
        editors[cell]=ticket; // new PreparingCellForEdit retires the old generation even on the same row
        return ticket;
    }

    private static NativeEditor? EndingNativeEditor(DataGrid grid,DataGridCellEditEndingEventArgs e)
    {
        if(Ancestor<DataGridCell>(e.EditingElement) is not {} cell ||
            LiveNativeEditors(grid)?.GetValueOrDefault(cell) is not {} ticket || !ticket.Mounted(grid) ||
            !ReferenceEquals(ticket.Row,e.Row) || !ReferenceEquals(ticket.Column,e.Column) ||
            !ReferenceEquals(ticket.Element,e.EditingElement) ||
            !ReferenceEquals(e.Column.GetCellContent(e.Row),e.EditingElement))return null;
        return ticket;
    }

    internal static void MarkAcceptedCellEdit(DataGrid grid,DataGridCellEditEndingEventArgs e)
    {
        if(e.EditAction!=DataGridEditAction.Commit || e.Cancel)return;
        var ticket=EndingNativeEditor(grid,e);
        // Preparing may have fired before the editor had a realized parent.
        // Do not replace an already tracked different generation here.
        if(ticket is null && Ancestor<DataGridCell>(e.EditingElement) is {} cell &&
            LiveNativeEditors(grid)?.ContainsKey(cell)!=true && ReferenceEquals(e.Column.GetCellContent(e.Row),e.EditingElement))
            ticket=TrackNativeEditor(grid,e.Row,e.Column,e.EditingElement);
        if(ticket is null || FindTextEditor(ticket.Element) is not {} box)return;
        ticket.AcceptedBox=box;
        ticket.AcceptedText=box.Text;
    }

    internal static bool TryFinishAcceptedCellEdit(DataGrid grid,DataGridCellEditEndingEventArgs e)
    {
        if(e.Cancel || e.EditAction is not (DataGridEditAction.Commit or DataGridEditAction.Cancel) ||
            EndingNativeEditor(grid,e) is not {Accepted:true})return false;
        // Same immutable accepted editor, not another application write.
        return true;
    }

    private static NativeEditor? AcceptedCurrentEditor(DataGrid grid)
    {
        if(EditingCellContent(grid) is not {} element || Ancestor<DataGridCell>(element) is not {} cell ||
            LiveNativeEditors(grid)?.GetValueOrDefault(cell) is not {Accepted:true} ticket ||
            !ReferenceEquals(ticket.Element,element) || !ticket.Mounted(grid))return null;
        return ticket;
    }

    internal static bool HasAcceptedCurrentCellEdit(DataGrid grid)=>AcceptedCurrentEditor(grid) is not null;

    // Opt-in readback diagnostics only; never retire a tracked editor here.
    // Bits: current content, current tracked, accepted, prior mark, other
    // accepted/unaccepted, grid/editor focus, row editing/adding/current,
    // current validation error, retirable binding.
    internal static uint NativeReadbackEditorFlags(DataGrid grid,FrameworkElement? content)
    {
        uint flags=0;
        void B(int bit,bool value){if(value)flags|=1u<<bit;}
        NativeEditor? current=null;
        B(0,content is not null);
        if(NativeEditors.TryGetValue(grid,out var editors))
        {
            if(content is not null && Ancestor<DataGridCell>(content) is {} cell &&
                editors.GetValueOrDefault(cell) is {} candidate && ReferenceEquals(candidate.Element,content) && candidate.Mounted(grid))
                current=candidate;
            B(1,current is not null);B(2,current?.Accepted==true);B(3,current?.AcceptedBox is not null);
            B(4,editors.Values.Any(e=>!ReferenceEquals(e,current) && e.Mounted(grid) && e.Accepted));
            B(5,editors.Values.Any(e=>!ReferenceEquals(e,current) && e.Mounted(grid) && !e.Accepted));
        }
        B(6,grid.IsKeyboardFocusWithin);B(7,content?.IsKeyboardFocusWithin==true);
        if(grid.Items is System.ComponentModel.IEditableCollectionView items)
        {
            B(8,items.IsEditingItem);B(9,items.IsAddingNew);
            B(10,items.IsEditingItem && ReferenceEquals(items.CurrentEditItem,grid.CurrentCell.Item));
        }
        if(content is not null)
        {
            var box=FindTextEditor(content);var cell=Ancestor<DataGridCell>(content);
            B(11,Validation.GetHasError(content) || box is not null && Validation.GetHasError(box) ||
                cell is not null && Validation.GetHasError(cell));
            B(12,box is not null && grid.CurrentCell.Column is {} column && RetirableAcceptedBinding(grid,column,box));
        }
        return flags;
    }

    private static bool FinishAcceptedCurrentEditor(DataGrid grid,Func<bool>? ownerCurrent)
    {
        if(EditingCellContent(grid) is null)return true;
        if(AcceptedCurrentEditor(grid) is not {} ticket || ownerCurrent?.Invoke()==false)return false;
        bool SameCell()=>ownerCurrent?.Invoke()!=false && ReferenceEquals(ticket.Source,grid.ItemsSource) &&
            ReferenceEquals(ticket.Item,grid.CurrentCell.Item) && ReferenceEquals(ticket.Column,grid.CurrentCell.Column);
        // A settled native row can retain its current cell's editing template.
        // If that exact accepted presentation has also lost focus, retire it
        // without replaying the cell's writer or moving the selection.
        if(SameCell() && LiveNativeEditors(grid) is {} editors &&
            RetireSettledNativeEditor(grid,editors,ticket,SameCell,currentPresentation:true))
            return SameCell() && NativeRowIdle(grid) && EditingCellContent(grid) is null;
        // Otherwise native WPF owns this current cell; only its genuine
        // duplicate CellEditEnding can close it. Never replay the writer.
        return SameCell() && ReferenceEquals(AcceptedCurrentEditor(grid),ticket) &&
            grid.CommitEdit(DataGridEditingUnit.Cell,true) && SameCell() && EditingCellContent(grid) is null;
    }

    private static bool HasTrackedEditingCell(DataGrid grid)=>LiveNativeEditors(grid)?.Count>0;
    private static bool HasUnacceptedTrackedEditor(DataGrid grid)=>LiveNativeEditors(grid)?.Values.Any(t=>!t.Accepted)==true;

    private static bool NativeRowIdle(DataGrid grid)=>grid.Items is System.ComponentModel.IEditableCollectionView
        {IsEditingItem:false,IsAddingNew:false};

    // Only after WPF itself has completed the row transaction, retire an
    // exact orphaned, accepted presentation. Neither an unsubmitted editor,
    // an automatic two-way source binding, nor another native row may change.
    private static bool RetireSettledNativeEditor(DataGrid grid,Dictionary<DataGridCell,NativeEditor> editors,
        NativeEditor edit,Func<bool>? ownerCurrent,bool currentPresentation=false)
    {
        bool ExactPresentation()
        {
            if(!grid.IsLoaded || !grid.IsVisible || !NativeRowIdle(grid))return false;
            var current=EditingCellContent(grid);
            var selected=ReferenceEquals(grid.CurrentCell.Item,edit.Item) && ReferenceEquals(grid.CurrentCell.Column,edit.Column);
            return (currentPresentation ? selected && ReferenceEquals(current,edit.Element) : current is null && !selected) &&
                edit.Mounted(grid) && edit.Accepted && edit.AcceptedBox is {} box && !edit.Cell.IsKeyboardFocusWithin &&
                RetirableAcceptedBinding(grid,edit.Column,box) && !Validation.GetHasError(edit.Cell) &&
                !Validation.GetHasError(edit.Element) && !Validation.GetHasError(box) &&
                editors.TryGetValue(edit.Cell,out var tracked) && ReferenceEquals(tracked,edit);
        }
        // Realization or an owner check can reenter. Revalidate the exact idle
        // presentation after the last owner check, immediately before mutation.
        if(ownerCurrent?.Invoke()==false || !ExactPresentation() || ownerCurrent?.Invoke()==false || !ExactPresentation())return false;
        edit.Cell.IsEditing=false; // only the detached presentation, after native owner is idle
        if(editors.TryGetValue(edit.Cell,out var tracked) && ReferenceEquals(tracked,edit))editors.Remove(edit.Cell);
        return true;
    }

    private static void RetireSettledNativeEditors(DataGrid grid,Func<bool>? ownerCurrent)
    {
        if(ownerCurrent?.Invoke()==false || !grid.IsLoaded || !grid.IsVisible || !NativeRowIdle(grid) ||
            EditingCellContent(grid) is not null || LiveNativeEditors(grid) is not {} editors)return;
        foreach(var edit in editors.Values.ToArray())
        {
            if(ownerCurrent?.Invoke()==false || !NativeRowIdle(grid) || EditingCellContent(grid) is not null)return;
            RetireSettledNativeEditor(grid,editors,edit,ownerCurrent);
        }
    }

    private static bool RetirableAcceptedBinding(DataGrid grid,DataGridColumn column,TextBox box)=>
        box.GetBindingExpression(TextBox.TextProperty)?.ParentBinding is {} binding &&
        (binding.Mode is System.Windows.Data.BindingMode.OneWay or System.Windows.Data.BindingMode.OneTime ||
         grid.Name=="EstimateGrid" && column.SortMemberPath is ("qty" or "price" or "purchase" or "work") &&
         binding.Mode==System.Windows.Data.BindingMode.TwoWay &&
         binding.UpdateSourceTrigger==System.Windows.Data.UpdateSourceTrigger.Explicit);

    // The collection transaction can outlive keyboard focus. Layout and
    // column commands must not mutate the grid while either operation is open.
    internal static bool HasPendingEdit(DataGrid? grid) =>
        grid?.Items is System.ComponentModel.IEditableCollectionView { IsEditingItem: true }
            or System.ComponentModel.IEditableCollectionView { IsAddingNew: true };

    // Layout actions must leave both a pending row transaction and a real
    // current editor intact, including after keyboard focus has moved.
    internal static bool HasLayoutBlockingEdit(DataGrid grid) =>
        HasPendingEdit(grid) || EditingCellContent(grid) is not null || HasTrackedEditingCell(grid);

    internal static bool HasActiveCellEditor(DataGrid grid) => ActiveEditorContent(grid) is not null;

    private static FrameworkElement? ActiveEditorContent(DataGrid grid) =>
        grid.IsKeyboardFocusWithin ? EditingCellContent(grid) : null;

    // Unlike keyboard input routing, cache reconciliation must also detect
    // an editor that has lost focus or is on a disabled cached page.
    internal static FrameworkElement? EditingCellContent(DataGrid grid) => EditingCellContent(grid,null,null);

    // Input and PreparingCellForEdit already have a realized row and cell. Use the
    // column's row overload instead of searching the grid generator by item on
    // every ownership check. No pin survives the gesture; a recycled or replaced
    // container must fail closed even if the item/column happen to compare equal.
    private static FrameworkElement? EditingCellContent(DataGrid grid, DataGridRow? mounted, DataGridCell? expected)
    {
        if (grid.CurrentCell is not { IsValid: true, Column: { } column } current) return null;
        if (mounted is not null && (!ReferenceEquals(mounted.Item,current.Item) ||
            !ReferenceEquals(grid.ItemContainerGenerator.ItemFromContainer(mounted),current.Item))) return null;
        InputObservation(grid)?.Record(mounted is null ? "editor_lookup_by_item" : "editor_lookup_mounted",0);
        var element = mounted is null ? column.GetCellContent(current.Item) : column.GetCellContent(mounted);
        if (element is null || Ancestor<DataGridCell>(element) is not { IsEditing: true } cell ||
            expected is not null && !ReferenceEquals(cell,expected) || cell.Column != column ||
            Ancestor<DataGrid>(cell) != grid || !ReferenceEquals(cell.DataContext,current.Item)) return null;
        return element;
    }

    // The summary persists on CellEditEnding, not RowEditEnding. WPF may
    // retain a row transaction even after its cell editor has closed.
    // CellEditEnding is raised before WPF leaves the editor. Its queued
    // continuation belongs to the old row and visible grid visit, not to
    // whichever transaction may be active when the Dispatcher gets here.
    internal static void FinishRowAfterCellEdit(DataGrid grid, DataGridCellEditEndingEventArgs e,
        DispatcherPriority priority, Func<bool> ownerCurrent, Action? after = null)
    {
        var source = grid.ItemsSource;
        var items = grid.Items;
        var row = e.Row.Item;
        var ending=EndingNativeEditor(grid,e);
        var retired = false;
        void Retire(object sender, DependencyPropertyChangedEventArgs args) => retired = true;
        bool Current() => !retired && grid.IsLoaded && grid.IsVisible && ownerCurrent() &&
            !retired && ReferenceEquals(grid.ItemsSource, source) && ReferenceEquals(grid.Items, items);
        grid.IsVisibleChanged += Retire;
        grid.Dispatcher.BeginInvoke(priority, new Action(() =>
        {
            try
            {
                if (Current() && !e.Cancel)
                {
                    var current=EditingCellContent(grid);
                    // A callback for the old edit must not end a replacement
                    // current editor, even if it happens to be the same row.
                    if((current is null || ending is not null && ReferenceEquals(ending,AcceptedCurrentEditor(grid))) &&
                       (items is System.ComponentModel.IEditableCollectionView view && ReferenceEquals(view.CurrentEditItem,row) ||
                        !HasPendingEdit(grid)))FinishIdleRowEdit(grid,Current);
                    // A later click may already have ended the original row.
                    // Retire only tracked, accepted orphans when native idle.
                    RetireSettledNativeEditors(grid,Current);
                }
                if (Current()) after?.Invoke();
            }
            finally { grid.IsVisibleChanged -= Retire; }
        }));
    }

    internal static bool FinishIdleRowEdit(DataGrid grid, Func<bool>? ownerCurrent = null)
    {
        if(!FinishAcceptedCurrentEditor(grid,ownerCurrent))return false;
        if (grid.Items is not System.ComponentModel.IEditableCollectionView { IsEditingItem: true } editView)
        {
            RetireSettledNativeEditors(grid,ownerCurrent);
            return ownerCurrent?.Invoke()!=false && !HasLayoutBlockingEdit(grid);
        }
        var itemsSource = grid.ItemsSource;
        var cell = grid.CurrentCell;
        var owner = editView.CurrentEditItem;
        bool SameContext() => ownerCurrent?.Invoke() != false && ReferenceEquals(grid.ItemsSource, itemsSource) &&
            ReferenceEquals(grid.Items, editView) &&
            ReferenceEquals(grid.CurrentCell.Item, cell.Item) &&
            ReferenceEquals(grid.CurrentCell.Column, cell.Column);

        if (EditingCellContent(grid) is not null || HasUnacceptedTrackedEditor(grid)) return false;
        // Realization and RowEditEnding can change the projection or begin
        // another edit. Never finish that other row on behalf of this refresh.
        if (!SameContext() || !editView.IsEditingItem || editView.IsAddingNew ||
            owner is null || !ReferenceEquals(editView.CurrentEditItem, owner)) return false;
        if(!grid.CommitEdit(DataGridEditingUnit.Row,true) || !SameContext() || HasPendingEdit(grid))return false;
        RetireSettledNativeEditors(grid,SameContext);
        return !HasLayoutBlockingEdit(grid) && SameContext() && !HasPendingEdit(grid);
    }

    // Focus can be on an inner toggle, presenter or text element of an editor.
    internal static bool IsEditorInput(DependencyObject? source)
    {
        for (var node = source; node is not null; node = Parent(node))
        {
            if (node is TextBoxBase or PasswordBox or ComboBox) return true;
            if (node is DataGridCell or DataGrid) return false;
        }
        return false;
    }

    internal static TextBox? FindTextEditor(DependencyObject? element)
    {
        if (element is null) return null;
        if (element is TextBox editor) return editor;
        if (element is not (Visual or Visual3D)) return null;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            if (FindTextEditor(VisualTreeHelper.GetChild(element, i)) is { } child) return child;
        return null;
    }

    private static T? Ancestor<T>(DependencyObject node) where T : DependencyObject
    {
        for (var parent = Parent(node); parent is not null; parent = Parent(parent))
            if (parent is T match) return match;
        return null;
    }

    private static DependencyObject? Parent(DependencyObject node) =>
        node is Visual or Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
}
