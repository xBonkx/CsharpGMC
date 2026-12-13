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

    private void QueueCharge(ActChargeKind kind)
    {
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

    // Read the latest charges after all earlier FIFO quantity writes. The
    // server compares the original document baseline and applies only this
    // charge under its transaction lock, preserving every other draft field.
    private static SqlServerDatabase.SaveResult SaveQueuedCharge(ActCommandTarget target,
        string revision, ActChargeKind kind, decimal value, CellWriteBaseline? baseline)
    {
        var details = SqlServerActs.ReadDetails(target.ConnectionString, target.ActId);
        if (details.Id != target.ActId || details.ContractId != target.ContractId ||
            details.Signed || details.ContractLocked ||
            !ActCommandPolicy.CanEditCharge(kind.ToString(), details.SmrMode,
                !string.IsNullOrEmpty(details.SectionAmountsJson)))
            return SqlServerDatabase.SaveResult.Fail("Акт или режим расчёта изменился.", revision);
        var next = WithCharge(details, kind, value);
        var edit = new SqlServerActs.ActDraftEdit(next.Number, next.Date, next.PeriodFrom,
            next.PeriodTo, next.Smr, next.Transport, next.Pnr, next.SmrBySystem,
            next.DsNo, next.DsDate, next.DsExtra);
        return SqlServerActs.SaveDraft(target.ConnectionString, target.ActId, edit, revision, target.ContractId,
            baseline, changedCharge: kind.ToString());
    }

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
