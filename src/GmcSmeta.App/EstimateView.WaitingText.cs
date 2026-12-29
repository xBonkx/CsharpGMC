using GmcSmeta.Core.Db;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Equal displayed percentages (including blank mixed headers) do not
    // imply equal operands. Published maps are immutable across readbacks.
    private sealed record WaitingMarkup(CostGroupKey? Key, ScopedCells? Numbers, ScopedFinancialBasis? Financial)
    {
        private SqlWriteValue? Value(long id,string field) =>
            Numbers?.Numbers.GetValueOrDefault((id,field))?.Value ??
            Financial?.Original.Graph.Cells.GetValueOrDefault(new(SqlWriteEntity.Position,id,field));

        internal bool Matches(WaitingMarkup? other,IReadOnlyList<long> ids)
        {
            if(other is null || Key!=other.Key)return false;
            if(ReferenceEquals(Numbers,other.Numbers) && ReferenceEquals(Financial,other.Financial))return true;
            foreach(var id in ids)
                if(Value(id,"work_cost")?.Equals(other.Value(id,"work_cost"))!=true ||
                    Value(id,"work_sell")?.Equals(other.Value(id,"work_sell"))!=true)return false;
            return true;
        }
    }

    // A denied BeginEdit has no editor to park. Keep text only, never a prepared
    // write. Re-enter the normal WPF route after the previous writer settles.
    private sealed record WaitingTarget(long Id, string Field, string Original, string Label,
        IReadOnlyList<long>? Members=null, string? Unit=null, string? Mode=null, WaitingMarkup? Markup=null)
    {
        // Virtual IDs can be reused after regrouping. Freeze only on capture,
        // never allocate another member array per keystroke or timer tick.
        internal WaitingTarget Freeze() => Members is null ? this : this with { Members=Members.ToArray() };

        internal bool SameAddress(WaitingTarget? other) => other is not null && Id==other.Id && Field==other.Field &&
            Mode==other.Mode && Unit==other.Unit && (Members is null ? other.Members is null :
                other.Members is not null && Members.SequenceEqual(other.Members) &&
                (Markup is null || Label==other.Label && Markup.Matches(other.Markup,Members)));

        internal bool Matches(WaitingTarget? other) => SameAddress(other) && Original==other!.Original;
    }

    private WaitingTarget? WaitingCell(DataGrid grid)
    {
        if (grid.CurrentCell is not { IsValid:true, Column:{} column } current) return null;
        return WaitingCell(grid,current.Item,column);
    }

    private WaitingTarget? WaitingCell(DataGrid grid,object item,DataGridColumn column)
    {
        switch (item)
        {
            case EditableEstimateRow { IsGroup:true, IsSystem:false, IsTypeHeader:false, OutOfKp:false } group
                when grid==EstimateGrid && _visibleEstimateMode=="estimate" && Field(column)=="name":
                return new(0,"name",group.Name,group.Name,group.GroupMemberIds,group.Unit,_temporaryGroupMode);
            case MaterialsRow { IsGroup:true, IsSystemHeader:false, IsSub:false, MemberIds.Length:>1 } merged
                when grid==MaterialsGrid && _visibleEstimateMode=="materials" && _materialsMode=="same" &&
                    ScopedMaterialsField(column.Header?.ToString() ?? "")=="name":
                return new(0,"name",merged.Name,merged.Name,MaterialsGroupMemberIds(merged),merged.Unit,_materialsMode);
            case SummaryRow { Kind:"pos", IsMerged:true, IsTransport:false, PositionId:0, SupplierGroupKey:null,
                    MemberIds.Length:>1 } combined
                when grid==SummaryGrid && _visibleEstimateMode=="summary" && _summaryMode=="same" &&
                    SummaryColumnKey(column)=="name":
                return new(0,"name",combined.Name,combined.Name,combined.MemberIds,combined.Unit,_summaryMode);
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
            case SummaryRow { Kind:"pos" or "system", IsTransport:false, MemberIds.Length:>0 } rate
                when grid==SummaryGrid && _visibleEstimateMode=="summary" && SummaryColumnKey(column)=="markup":
                var selector=SummaryGroupKey(rate,_summaryMode);
                if(selector is null && (rate.Kind!="pos" || rate.MemberIds is not [var id] || id!=rate.PositionId))
                    return null;
                return new(rate.PositionId,"markup",SummaryInlineText(rate,"markup")!,rate.Name,
                    rate.MemberIds,rate.Unit,_summaryMode,new(selector,_scopedSummaryNumbers,_scopedSummaryFinancial));
            case SummaryRow { PositionId:>0, IsPositionRow:true, IsMerged:false, IsTransport:false } summary
                when grid == SummaryGrid && _visibleEstimateMode=="summary":
                var code = SummaryColumnKey(column);
                var native = ScopedSummaryIdentityTextField(code) ?? ScopedSummaryNumericField(code);
                return native is not null && code!="markup" && SummaryInlineText(summary,code) is {} text
                    ? new(summary.PositionId,native,text,summary.Name) : null;
            default: return null;
        }
    }

    // ResetScopedQueue retires the queue after publication. A fresh editor
    // will create its own queue. An actual block or conflict still wins.
    private bool WaitingOwnerReady => !_detached && IsLoaded && !_serverConflict && _saveError is null &&
        _scopedUnresolved is null && !_inlineStagesOn && _estimate is {Locked:false} &&
        _scopedReadNonce is not null && _scopedQueue?.Blocked!=true && !HasCellRecovery;

    private static readonly DependencyProperty WaitingTextProperty = DependencyProperty.RegisterAttached(
        "WaitingText",typeof(WaitingText),typeof(EstimateView));

    internal static bool AppendWaitingText(DataGrid grid, DataGridCell cell, string text) =>
        grid.GetValue(WaitingTextProperty) is WaitingText draft && draft.Append(cell,text);

    internal static bool HandleWaitingKey(DataGrid grid,Key key) =>
        grid.GetValue(WaitingTextProperty) is WaitingText draft && draft.HandleKey(key);

    internal bool BeginWaitingText(DataGrid grid, DataGridCell cell, string text)
    {
        if (!WaitingOwnerReady || grid.GetValue(WaitingTextProperty) is not null ||
            WaitingCell(grid) is not {} target ||
            !(_scopedWritePending || _saveAwaitingReadback ||
              target.Field=="name" && (grid==MaterialsGrid && _materialsLoading || grid==SummaryGrid && _summaryLoading) &&
              _costTabPreviews.Values.Any(p=>p.Settled && p.Materials==(grid==MaterialsGrid) &&
                  p.DisplayProperty==nameof(MaterialsRow.PreviewIdentityName))) ||
            target.Field is not ("name" or "markup") && !(_saveAwaitingReadback && _refreshing) && _scopedCellBurst is not {Accepted.Count:>0} ||
            AdornerLayer.GetAdornerLayer(cell) is not {} layer) return false;
        var draft = new WaitingText(this,grid,cell,target,layer);
        grid.SetValue(WaitingTextProperty,draft);
        layer.Add(draft);
        return draft.Append(cell,text);
    }

    private class WaitingLabel : Adorner
    {
        internal readonly TextBlock preview;
        internal WaitingLabel(DataGrid grid,DataGridCell cell) : base(cell)
        {
            IsHitTestVisible=false;
            preview=new TextBlock { Background=Brushes.White, Foreground=Brushes.RoyalBlue,
                FontSize=grid.FontSize, Padding=LayoutSpacing.Get("LayoutWaitingTextPadding"), TextTrimming=TextTrimming.CharacterEllipsis };
            AddVisualChild(preview);
            // A virtualized cell can be reused before the next timer tick.
            var item=cell.DataContext;
            Loaded+=(_,_)=>cell.DataContextChanged+=Recycled;
            void Recycled(object sender,DependencyPropertyChangedEventArgs e)
            {
                if(ReferenceEquals(item,e.NewValue))return;
                Visibility=Visibility.Hidden;
                cell.DataContextChanged-=Recycled;
            }
            Unloaded+=(_,_)=>cell.DataContextChanged-=Recycled;
        }

        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => preview;
        protected override Size MeasureOverride(Size size) { preview.Measure(size); return AdornedElement.RenderSize; }
        protected override Size ArrangeOverride(Size size) { preview.Arrange(new Rect(size)); return size; }

    }

    private sealed class WaitingText : WaitingLabel
    {
        private readonly EstimateView page;
        private readonly DataGrid grid;
        private readonly DataGridColumn column;
        private readonly WaitingTarget target;
        private readonly AdornerLayer layer;
        private readonly DispatcherTimer timer;
        private readonly long started = Environment.TickCount64;
        private readonly Dictionary<int,WaitingLabel> labels=[];
        private readonly Func<bool> ownsVisit;
        private bool enter;
        private readonly List<WaitingTarget?> followingTargets=[];
        // Raw keystrokes after Enter are not part of the sealed first edit.
        // This is transient UI text, never an admitted write or an SQL target.
        private List<string>? following;

        internal WaitingText(EstimateView page, DataGrid grid, DataGridCell cell, WaitingTarget target, AdornerLayer layer)
            : base(grid,cell)
        {
            this.page=page; this.grid=grid; this.target=target.Freeze(); this.layer=layer;
            column=cell.Column;
            var floor=page._scopedCursor;var nonce=page._scopedReadNonce;var session=page._scopedSession;
            var connection=page._sqlConnectionString;var mode=page._visibleEstimateMode;
            ownsVisit=()=>floor is not null && page._scopedCursor?.IsCompletedContinuationOf(floor)==true &&
                page._scopedReadNonce==nonce && page._scopedSession==session && page._sqlConnectionString==connection &&
                page._visibleEstimateMode==mode;
            grid.Unloaded+=UnloadedGrid;
            timer=new DispatcherTimer(TimeSpan.FromMilliseconds(25),DispatcherPriority.Background,Tick,grid.Dispatcher);
        }

        private bool Current() => page.WaitingOwnerReady && grid.IsKeyboardFocusWithin && grid.IsVisible && grid.IsEnabled && !grid.IsReadOnly &&
            column.Visibility==Visibility.Visible && !column.IsReadOnly &&
            grid.CurrentCell.Column==column && ownsVisit() &&
            target.Matches(page.WaitingCell(grid));

        internal bool Append(DataGridCell cell,string text)
        {
            if (!Current() || cell.Column!=column || cell.IsEditing) { Finish(false); return false; }
            if(enter)
            {
                following??=[""];
                following[^1]+=text;
                ShowFollowing(following.Count-1);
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
                enter=true;
                int start=grid.Items.IndexOf(grid.CurrentCell.Item);
                int i=start+followingTargets.Count+1;
                // Capture before the projection changes. Never infer a destination
                // by row number when forwarding the text after readback.
                if(followingTargets.Count<SqlWriteQueueMode.MaxPendingCommands)
                    followingTargets.Add(start>=0 && i<grid.Items.Count ?
                        page.WaitingCell(grid,grid.Items[i],column)?.Freeze():null);
            }
            else if (key==Key.Back)
            {
                if(enter)
                {
                    if(following is {Count:>0} && following[^1].Length>0)
                    {
                        following[^1]=TrimLast(following[^1]);
                        ShowFollowing(following.Count-1);
                    }
                }
                else if((preview.Text=TrimLast(preview.Text)).Length==0) Finish(true);
            }
            return true;
        }

        // Only paint the exact visible sibling. The active editor and SQL
        // selection still advance through normal Enter, one confirmed row at a time.
        private void ShowFollowing(int index)
        {
            if(target.Field!="name" || following is null || index>=followingTargets.Count ||
                followingTargets[index] is not {Field:"name"} expected)return;
            var text=following[index];
            var slot=grid.Items.IndexOf(grid.CurrentCell.Item)+index+1;
            var item=slot<grid.Items.Count?grid.Items[slot]:null;
            var cell=text.Length!=0 && item is not null && expected.Matches(page.WaitingCell(grid,item,column))
                ? VisualAncestor<DataGridCell>(column.GetCellContent(item)):null;
            if(labels.TryGetValue(index,out var label) && label.AdornedElement!=cell)
            {
                layer.Remove(label);
                labels.Remove(index);
                label=null;
            }
            if(cell is null)return;
            if(label is null)
            {
                labels[index]=label=new WaitingLabel(grid,cell);
                layer.Add(label);
            }
            label.preview.Text=text;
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
            // Only a series of exact name targets may span multiple Enter keys.
            while(following.Count>0 && following[0].Length!=0)
            {
                if(followingTargets.Count==0 || followingTargets[0] is not {} next ||
                    (following.Count>2 || following.Count==2 && following[1].Length!=0) &&
                        (target.Field!="name" || next.Field!="name") ||
                    !ownsVisit() || !page.WaitingOwnerReady || !grid.IsVisible || !grid.IsKeyboardFocusWithin ||
                    grid.CurrentCell.Column!=column || !next.Matches(page.WaitingCell(grid)) ||
                    column.GetCellContent(grid.CurrentCell.Item) is not {} content)return false;
                string value=following[0];
                if(!Type(content,value) || !ownsVisit() || grid.CurrentCell.Column!=column ||
                    !next.SameAddress(page.WaitingCell(grid)))return false;
                if(grid.GetValue(WaitingTextProperty) is WaitingText draft && !ReferenceEquals(draft,this) &&
                    draft.Current() && next.Matches(draft.target) && !draft.enter && draft.preview.Text==value)
                {
                    // Transfer the already captured addresses, never recapture by index.
                    if(following.Count>1)
                    {
                        draft.enter=true;
                        draft.following=following.Skip(1).ToList();
                        draft.followingTargets.AddRange(followingTargets.Skip(1));
                        for(int i=0;i<draft.following.Count;i++)draft.ShowFollowing(i);
                    }
                    return true;
                }
                if(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)) is not {IsKeyboardFocusWithin:true} editor ||
                    editor.Text!=value || following.Count>1 && !Enter(editor))return false;
                following.RemoveAt(0);
                followingTargets.RemoveAt(0);
            }
            return following.All(string.IsNullOrEmpty);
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
            foreach(var label in labels.Values)layer.Remove(label);
            layer.Remove(this);
            if (discard || preview.Text.Length==0) return;
            if (resume && Current() && GridEditInteraction.EditingCellContent(grid) is null &&
                column.GetCellContent(grid.CurrentCell.Item) is {} content)
            {
                if (Type(content,preview.Text) && GridEditInteraction.EditingCellContent(grid) is {} editor &&
                    GridEditInteraction.FindTextEditor(editor) is {IsKeyboardFocusWithin:true} box &&
                    box.Text==preview.Text && grid.CurrentCell.Column==column && target.SameAddress(page.WaitingCell(grid)))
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
            page.PreserveComplexCostDraft(target.Members?.ToArray() ?? [target.Id],target.Field,preview.Text,target.Label,null,_=>{},
                "Ячейка изменилась во время сверки. Ввод не отправлен.");
        }
    }
}
