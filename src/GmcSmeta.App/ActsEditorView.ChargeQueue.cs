using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    private TextBox ChargeEditor(ActChargeKind kind) => kind switch
    {
        ActChargeKind.Smr => SmrInput,
        ActChargeKind.Transport => TrInput,
        _ => PnrInput,
    };

    private static string ChargeLabel(ActChargeKind kind) => kind switch
    {
        ActChargeKind.Smr => "СМР",
        ActChargeKind.Transport => "Транспорт",
        _ => "ПНР",
    };

    private static decimal ChargeValue(SqlServerActs.ActDetails details, ActChargeKind kind) => kind switch
    {
        ActChargeKind.Smr => details.Smr,
        ActChargeKind.Transport => details.Transport,
        _ => details.Pnr,
    };

    private static SqlServerActs.ActDetails WithCharge(SqlServerActs.ActDetails details, ActChargeKind kind, decimal value) =>
        kind switch
        {
            ActChargeKind.Smr => details with { Smr = value },
            ActChargeKind.Transport => details with { Transport = value },
            _ => details with { Pnr = value },
        };

    private bool ChargeEditorActive() => SmrInput.IsKeyboardFocusWithin ||
        TrInput.IsKeyboardFocusWithin || PnrInput.IsKeyboardFocusWithin;

    internal bool DiscardActChargeTabDraft(Func<bool> ownerCurrent)
    {
        var focused = Enum.GetValues<ActChargeKind>().FirstOrDefault(k => ChargeEditor(k) is
            { IsKeyboardFocusWithin: true, IsEnabled: true, IsReadOnly: false });
        var box = ChargeEditor(focused);
        if (!box.IsKeyboardFocusWithin || !box.IsEnabled || box.IsReadOnly) return true;
        if (_details is not { } details || _scopedInputs?.Charges.TryGetValue(focused, out var basis) != true) return false;
        var value = ChargeValue(details, focused);
        var target = SqlActChargeCommand.Target(basis);
        // If a former charge / financial command is already admitted, restore
        // that exact after-image, not the older confirmed value. No retry.
        var pending = _actCells?.Entries.Select(e => e.Pending).Reverse() ??
            (_scopedPending is { } own ? new[] { own } : Array.Empty<ScopedPending>());
        foreach (var write in pending)
        {
            if (!ScopedPendingDocumentCurrent(write)) return false;
            var i = SqlWriteReceipt.FindTarget(write.Command.Intent, target);
            if (i < 0) continue;
            if (write.Command.Intent.Changes[i].Desired.Value is not double amount) return false;
            value = Money.FromDouble(amount);
            break;
        }
        var generation = _actLoadGeneration; var attachment = _exportAttachmentGeneration;
        var inputs = _scopedInputs; var act = _actId; var nonce = _scopedReadNonce;
        var discarded=GridEditInteraction.TryDiscardTabText(box, FormatChargeInput(value), () => ownerCurrent() &&
            IsVisible && generation == _actLoadGeneration && attachment == _exportAttachmentGeneration &&
            ReferenceEquals(inputs, _scopedInputs) && act == _actId && nonce == _scopedReadNonce);
        if(discarded) _ownedChargeDrafts.Remove(focused);
        return discarded;
    }

    private void QueueCharge(ActChargeKind kind)
    {
        if (GridEditInteraction.ConsumeDiscardedTabText(ChargeEditor(kind)))
        { _ownedChargeDrafts.Remove(kind); SignalActCellInput(); return; }
        _ownedChargeDrafts.Remove(kind,out var draft);
        if(_building) { PreserveActDraft(draft); return; }
        if(_scopedReadNonce is not null || draft is not null)
        {
            SignalActCellInput();
            if(draft is {Retired:false} && ActInputOwnerCurrent(draft.Owner) && ReferenceEquals(draft.Editor,ChargeEditor(kind)) &&
                _scopedInputs?.Charges.TryGetValue(kind,out var basis)==true &&
                (ScopedCanSubmit || CanAdmitActCell(basis,SqlActChargeCommand.Target(basis)))) CommitScopedCharge(kind);
            else PreserveActDraft(draft);
            return;
        }
        if (_building || _loadingAct || _loadFailed || _signed || _contractLocked ||
            _sheet is null || _details is null || _totals is null || Current is not { } current)
            return;
        var existing = _quantitySession;
        var target = existing?.Target ?? CaptureActCommand();
        var details = existing?.PreviewDetails ?? _details;
        var editor = ChargeEditor(kind);
        if (!ActCommandPolicy.CanEditCharge(kind.ToString(), _isPosSmr ? "pos" : details.SmrMode,
            !string.IsNullOrEmpty(details.SectionAmountsJson))) return;
        if (target is null || (existing is not null && !CanEditQueuedQuantity))
        {
            editor.Text = Money.Format(ChargeValue(details, kind));
            SetStatus("Изменение суммы не принято: завершите текущую операцию.", true);
            return;
        }
        var raw = editor.Text;
        var old = ChargeValue(details, kind);
        decimal value;
        try
        {
            value = string.IsNullOrWhiteSpace(raw) ? 0m :
                NumberText.Parse(raw) ?? throw new InvalidOperationException("Некорректная сумма.");
            if (!ActCommandPolicy.ValidCharges(value, 0m, 0m))
                throw new InvalidOperationException("Недопустимая сумма.");
        }
        catch (Exception)
        {
            editor.Text = Money.Format(old);
            SetStatus("Некорректная сумма " + ChargeLabel(kind) + ": " + raw, true);
            return;
        }
        if (Math.Abs(old - value) < 0.005m)
        {
            editor.Text = Money.Format(old);
            return;
        }
        var session = existing ?? new QuantitySession(target, _sheet, details);
        if (session.Edits.Count >= 10000)
        {
            editor.Text = Money.Format(old);
            SetStatus("Очередь КС-2 заполнена. Завершите сверку.", true);
            return;
        }
        if (existing is null) BeginQuantitySession(session);
        session.PreviewDetails = WithCharge(details, kind, value);
        session.Edits.Add(new(0, value, "", false, raw, ChargeLabel(kind), kind));
        editor.Text = Money.Format(value);
        var contractValue = kind switch
        {
            ActChargeKind.Smr => _totals.Smr,
            ActChargeKind.Transport => _totals.Transport,
            _ => _totals.Pnr,
        };
        var other = _acts.Where(a => a.Id != current.Id).Sum(a => kind switch
        {
            ActChargeKind.Smr => a.Smr,
            ActChargeKind.Transport => a.Transport,
            _ => a.Pnr,
        });
        if (value - (contractValue - other) > 0.005m)
            session.ChargeWarning = "Внимание: " + ChargeLabel(kind) +
                " больше остатка по договору на " + Money.Format(value - (contractValue - other));
        ScheduleQuantityTotals(session);
        if (existing is null) _ = DrainQuantityQueueAsync(session);
        SetStatus("Сохранение КС-2… " + (session.Edits.Count - session.Confirmed) + " правок");
    }

    // Same FIFO and baseline; the server checks the current header under
    // the write transaction instead of reading it on a second connection.
    private static SqlServerDatabase.SaveResult SaveQueuedCharge(ActCommandTarget target,
        string revision, ActChargeKind kind, decimal value, CellWriteBaseline? baseline) =>
        SqlServerActs.SaveCharge(target.ConnectionString, target.ActId, target.ContractId,
            kind.ToString(), value, revision, baseline);

    private void CaptureActiveChargeForRecovery(QuantitySession session)
    {
        foreach (var kind in new[] { ActChargeKind.Smr, ActChargeKind.Transport, ActChargeKind.Pnr })
        {
            var editor = ChargeEditor(kind);
            if (editor.IsKeyboardFocusWithin)
                session.Edits.Add(new(0, 0m, "", false, editor.Text, ChargeLabel(kind), kind));
        }
    }
}
