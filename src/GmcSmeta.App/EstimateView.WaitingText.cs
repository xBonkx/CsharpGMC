using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // A denied BeginEdit has no editor to park. Keep text only, never a prepared
    // write. Re-enter the normal WPF route after the previous writer settles.
    private sealed record WaitingTarget(long Id, string Field, string Original, string Label);

    private WaitingTarget? WaitingCell(DataGrid grid)
    {
        if (grid.CurrentCell is not { IsValid:true, Column:{} column } current) return null;
        switch (current.Item)
        {
            case EditableEstimateRow { IsSystem:false, IsVirtual:false, IsSub:false, IsGroup:false,
                    IsAreaSummary:false, OutOfKp:false, Id:>0 } row when grid == EstimateGrid && _visibleEstimateMode=="estimate":
                var field = Field(column);
                var value = field switch
                {
                    "name"=>row.Name, "unit"=>row.Unit, "qty"=>row.QtyText, "price"=>row.PriceText,
                    "purchase_price"=>row.PurchaseText, "work_price"=>row.WorkText, "note"=>row.Note, _=>null
                };
                return value is null ? null : new(row.Id,field!,value,row.Name);
            case MaterialsRow { PositionId:>0, IsSystemHeader:false, IsGroup:false, IsSub:false } material
                when grid == MaterialsGrid && _visibleEstimateMode=="materials":
                var key = ScopedMaterialsField(column.Header?.ToString() ?? "");
                return key is "name" or "unit" or "qty" or "price" or "purchase_price" or "cost_note"
                    ? new(material.PositionId,key,ScopedMaterialsInput(material,key),material.Name) : null;
            case SummaryRow { PositionId:>0, IsPositionRow:true, IsMerged:false, IsTransport:false } summary
                when grid == SummaryGrid && _visibleEstimateMode=="summary":
                var code = SummaryColumnKey(column);
                var native = ScopedSummaryIdentityTextField(code) ?? ScopedSummaryNumericField(code);
                return native is not null && code!="markup" && SummaryInlineText(summary,code) is {} text
                    ? new(summary.PositionId,native,text,summary.Name) : null;
            default: return null;
        }
    }

    private bool WaitingOwnerReady => !_detached && IsLoaded && !_serverConflict && _saveError is null &&
        _scopedUnresolved is null && !_inlineStagesOn && _estimate is {Locked:false} &&
        _scopedReadNonce is not null && _scopedQueue is {Blocked:false} && !HasCellRecovery;

    private static readonly DependencyProperty WaitingTextProperty = DependencyProperty.RegisterAttached(
        "WaitingText",typeof(WaitingText),typeof(EstimateView));

    internal static bool AppendWaitingText(DataGrid grid, DataGridCell cell, string text) =>
        grid.GetValue(WaitingTextProperty) is WaitingText draft && draft.Append(cell,text);

    internal static bool HandleWaitingKey(DataGrid grid,Key key) =>
        grid.GetValue(WaitingTextProperty) is WaitingText draft && draft.HandleKey(key);

    internal bool BeginWaitingText(DataGrid grid, DataGridCell cell, string text)
    {
        if (!WaitingOwnerReady || !(_saveAwaitingReadback && _refreshing ||
            _scopedCellBurst is {Accepted.Count:>0} && (_saveAwaitingReadback || _scopedWritePending)) ||
            grid.GetValue(WaitingTextProperty) is not null ||
            WaitingCell(grid) is not {} target || AdornerLayer.GetAdornerLayer(cell) is not {} layer) return false;
        var draft = new WaitingText(this,grid,cell,target,layer);
        grid.SetValue(WaitingTextProperty,draft);
        layer.Add(draft);
        return draft.Append(cell,text);
    }

    private sealed class WaitingText : Adorner
    {
        private readonly EstimateView page;
        private readonly DataGrid grid;
        private readonly DataGridColumn column;
        private readonly WaitingTarget target;
        private readonly AdornerLayer layer;
        private readonly DispatcherTimer timer;
        private readonly long started = Environment.TickCount64;
        private readonly TextBlock preview;
        private readonly Guid? epoch;
        private bool enter;

        internal WaitingText(EstimateView page, DataGrid grid, DataGridCell cell, WaitingTarget target, AdornerLayer layer)
            : base(cell)
        {
            this.page=page; this.grid=grid; this.target=target; this.layer=layer;
            column=cell.Column; epoch=page._scopedCursor?.ProtocolEpoch;
            IsHitTestVisible=false;
            preview=new TextBlock { Background=Brushes.White, Foreground=Brushes.RoyalBlue,
                FontSize=grid.FontSize, Padding=new Thickness(5,4,3,0), TextTrimming=TextTrimming.CharacterEllipsis };
            AddVisualChild(preview);
            grid.Unloaded+=UnloadedGrid;
            timer=new DispatcherTimer(TimeSpan.FromMilliseconds(25),DispatcherPriority.Background,Tick,grid.Dispatcher);
        }

        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => preview;
        protected override Size MeasureOverride(Size size) { preview.Measure(size); return AdornedElement.RenderSize; }
        protected override Size ArrangeOverride(Size size) { preview.Arrange(new Rect(size)); return size; }

        private bool Current() => page.WaitingOwnerReady && grid.IsKeyboardFocusWithin && grid.IsVisible && grid.IsEnabled && !grid.IsReadOnly &&
            column.Visibility==Visibility.Visible && !column.IsReadOnly &&
            grid.CurrentCell.Column==column && page._scopedCursor?.ProtocolEpoch==epoch &&
            page.WaitingCell(grid) is {} now && now.Id==target.Id && now.Field==target.Field && now.Original==target.Original;

        internal bool Append(DataGridCell cell,string text)
        {
            if (!Current() || cell.Column!=column || cell.IsEditing) { Finish(false); return false; }
            enter=false;
            preview.Text+=text;
            return true;
        }

        internal bool HandleKey(Key key)
        {
            if (!Current() || GridEditInteraction.EditingCellContent(grid) is not null)
            {
                Finish(false);
                return false;
            }
            if (key==Key.Escape) Finish(true);
            else if (key==Key.Enter) enter=true;
            else if (key==Key.Back)
            {
                enter=false;
                var last=System.Globalization.StringInfo.ParseCombiningCharacters(preview.Text)[^1];
                if (last==0) Finish(true);
                else preview.Text=preview.Text[..last];
            }
            return true;
        }

        private void UnloadedGrid(object sender,RoutedEventArgs e) => Finish(false);

        private void Tick(object? sender,EventArgs e)
        {
            if (!Current() || Environment.TickCount64-started>10000) { Finish(false); return; }
            if (page._refreshing || page._saveAwaitingReadback || page._scopedWritePending ||
                page._scopedCellBurst is not null || grid==page.MaterialsGrid && page._materialsLoading ||
                grid==page.SummaryGrid && page._summaryLoading) return;
            Finish(false, resume:true);
        }

        private void Finish(bool discard,bool resume=false)
        {
            if (grid.GetValue(WaitingTextProperty)!=this) return;
            timer.Stop();
            grid.Unloaded-=UnloadedGrid;
            grid.ClearValue(WaitingTextProperty);
            layer.Remove(this);
            if (discard || preview.Text.Length==0) return;
            if (resume && Current() && GridEditInteraction.EditingCellContent(grid) is null &&
                column.GetCellContent(grid.CurrentCell.Item) is {} content)
            {
                var input=new TextCompositionEventArgs(Keyboard.PrimaryDevice,
                    new TextComposition(InputManager.Current,content,preview.Text))
                    { RoutedEvent=TextCompositionManager.PreviewTextInputEvent };
                content.RaiseEvent(input);
                if (input.Handled && GridEditInteraction.EditingCellContent(grid) is {} editor &&
                    GridEditInteraction.FindTextEditor(editor) is {IsKeyboardFocusWithin:true} box &&
                    box.Text==preview.Text && grid.CurrentCell.Column==column && page.WaitingCell(grid)?.Id==target.Id)
                {
                    if (enter && Current()) GridEditInteraction.TryCommitEditor(grid);
                    return;
                }
            }
            page.PreserveComplexCostDraft([target.Id],target.Field,preview.Text,target.Label,null,_=>{},
                "Ячейка изменилась во время сверки. Ввод не отправлен.");
        }
    }
}
