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
        return WaitingCell(grid,current.Item,column);
    }

    private WaitingTarget? WaitingCell(DataGrid grid,object item,DataGridColumn column)
    {
        switch (item)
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
        private readonly Func<bool> ownsVisit;
        private bool enter;
        private WaitingTarget? next;
        // Raw keystrokes after Enter are not part of the sealed first edit.
        // This is transient UI text, never an admitted write or an SQL target.
        private List<string>? following;

        internal WaitingText(EstimateView page, DataGrid grid, DataGridCell cell, WaitingTarget target, AdornerLayer layer)
            : base(cell)
        {
            this.page=page; this.grid=grid; this.target=target; this.layer=layer;
            column=cell.Column;
            var floor=page._scopedCursor;var nonce=page._scopedReadNonce;var session=page._scopedSession;
            var connection=page._sqlConnectionString;var mode=page._visibleEstimateMode;
            ownsVisit=()=>floor is not null && page._scopedCursor?.IsCompletedContinuationOf(floor)==true &&
                page._scopedReadNonce==nonce && page._scopedSession==session && page._sqlConnectionString==connection &&
                page._visibleEstimateMode==mode;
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
            grid.CurrentCell.Column==column && ownsVisit() &&
            page.WaitingCell(grid) is {} now && now.Id==target.Id && now.Field==target.Field && now.Original==target.Original;

        internal bool Append(DataGridCell cell,string text)
        {
            if (!Current() || cell.Column!=column || cell.IsEditing) { Finish(false); return false; }
            if(enter)
            {
                following??=[""];
                following[^1]+=text;
            }
            else preview.Text+=text;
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
            else if (key==Key.Enter)
            {
                if(Keyboard.Modifiers!=ModifierKeys.None) { Finish(false); return false; }
                if(enter) (following??=[""]).Add("");
                else
                {
                    enter=true;
                    int i=grid.Items.IndexOf(grid.CurrentCell.Item);
                    next=i>=0 && i+1<grid.Items.Count ? page.WaitingCell(grid,grid.Items[i+1],column):null;
                }
            }
            else if (key==Key.Back)
            {
                if(enter)
                {
                    if(following is {Count:>0} && following[^1].Length>0) following[^1]=TrimLast(following[^1]);
                }
                else if((preview.Text=TrimLast(preview.Text)).Length==0) Finish(true);
            }
            return true;
        }

        private static string TrimLast(string text) => text.Length==0?"":text[..System.Globalization.StringInfo.ParseCombiningCharacters(text)[^1]];

        private static bool Type(FrameworkElement source,string value)
        {
            var input=new TextCompositionEventArgs(Keyboard.PrimaryDevice,new TextComposition(InputManager.Current,source,value))
                {RoutedEvent=TextCompositionManager.PreviewTextInputEvent};
            source.RaiseEvent(input);
            return input.Handled;
        }

        // Send the original unmodified Enter through the editor, including WPF's normal
        // validation and movement. A rejected edit must never force CurrentCell to advance.
        private static bool Enter(UIElement source)
        {
            if(Keyboard.Modifiers!=ModifierKeys.None || !source.IsKeyboardFocusWithin ||
                PresentationSource.FromVisual(source) is not {} presentation)return false;
            var key=new KeyEventArgs(Keyboard.PrimaryDevice,presentation,Environment.TickCount,Key.Enter)
                {RoutedEvent=Keyboard.PreviewKeyDownEvent};
            source.RaiseEvent(key);
            if(!key.Handled && source.IsKeyboardFocusWithin)
            {
                key.RoutedEvent=Keyboard.KeyDownEvent;
                source.RaiseEvent(key);
            }
            return key.Handled;
        }

        private bool ForwardFollowing()
        {
            if(following is null || following.All(string.IsNullOrEmpty))return true;
            // Do not guess across a header, an unmounted/changed target, another
            // column or multiple unseen moves. Preserve the unaddressed text instead.
            if(following.Count>2 || following.Count==2 && following[1].Length!=0 ||
                following[0].Length==0 || next is null || !ownsVisit() || !page.WaitingOwnerReady ||
                !grid.IsVisible || !grid.IsKeyboardFocusWithin || grid.CurrentCell.Column!=column ||
                page.WaitingCell(grid)!=next || column.GetCellContent(grid.CurrentCell.Item) is not {} content)return false;
            string value=following[0];
            if(!Type(content,value) || !ownsVisit() || grid.CurrentCell.Column!=column ||
                page.WaitingCell(grid) is not {} actual || actual.Id!=next.Id || actual.Field!=next.Field)return false;
            if(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)) is {IsKeyboardFocusWithin:true} editor &&
                editor.Text==value)
                return following.Count==1 || Enter(editor);
            if(grid.GetValue(WaitingTextProperty) is WaitingText draft && !ReferenceEquals(draft,this) &&
                draft.Current() && draft.target==next && !draft.enter && draft.preview.Text==value)
                return following.Count==1 || draft.HandleKey(Key.Enter);
            return false;
        }

        private void PreserveFollowing()
        {
            if(following is null || following.All(string.IsNullOrEmpty))return;
            var record=page._cellRecovery.BeginContract(page._contractId,target.Field,string.Join(Environment.NewLine,following),
                "Ввод после Enter: следующая ячейка не подтверждена");
            page._cellRecovery.RecordFailure(record,false,"Текст не отправлен автоматически. Проверьте ячейку перед ручным вводом.");
            page.AttachSaveCloseGuard();
            page.ScheduleCellRecoveryReport();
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
                if (Type(content,preview.Text) && GridEditInteraction.EditingCellContent(grid) is {} editor &&
                    GridEditInteraction.FindTextEditor(editor) is {IsKeyboardFocusWithin:true} box &&
                    box.Text==preview.Text && grid.CurrentCell.Column==column && page.WaitingCell(grid)?.Id==target.Id)
                {
                    if(enter && Current() && Enter(box))
                    {
                        if(!ForwardFollowing()) PreserveFollowing();
                    }
                    else PreserveFollowing();
                    return;
                }
            }
            PreserveFollowing();
            page.PreserveComplexCostDraft([target.Id],target.Field,preview.Text,target.Label,null,_=>{},
                "Ячейка изменилась во время сверки. Ввод не отправлен.");
        }
    }
}
