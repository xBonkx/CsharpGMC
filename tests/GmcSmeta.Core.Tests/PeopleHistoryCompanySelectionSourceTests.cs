using System.Text.Json;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class PeopleHistoryCompanySelectionSourceTests
{
    [Fact]
    public void NativeAccessSnapshotSerializesAbsentCompanyAsExplicitNull()
    {
        var snapshot = new AccessSnapshot([], [], "intro", "", null, "", "", Guid.NewGuid());
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(snapshot));
        Assert.True(json.RootElement.TryGetProperty("CompanyId", out var company));
        Assert.Equal(JsonValueKind.Null, company.ValueKind);
    }

    [Fact]
    public void RestoreHistoryDistinguishesExplicitNullFromOmittedCompanyField()
    {
        var source = AppResourceSource.ReadSource("PeopleWindow.xaml.cs");
        var restore = source[source.IndexOf("private void RestoreHistory", StringComparison.Ordinal)..
            source.IndexOf("private async void History_Changed", StringComparison.Ordinal)];
        var present = restore.IndexOf("if (root.TryGetProperty(\"CompanyId\", out var company))", StringComparison.Ordinal);
        var explicitNull = restore.IndexOf("if (company.ValueKind == JsonValueKind.Null)", present, StringComparison.Ordinal);
        var clear = restore.IndexOf("CompanyBox.SelectedItem = null;", explicitNull, StringComparison.Ordinal);
        var numeric = restore.IndexOf("else if (company.ValueKind == JsonValueKind.Number && company.TryGetInt64(out var companyId))", clear, StringComparison.Ordinal);
        var exact = restore.IndexOf("CompanyBox.SelectedItem = _companies.FirstOrDefault(x => x.Id == companyId);", numeric, StringComparison.Ordinal);
        Assert.True(present >= 0 && explicitNull > present && clear > explicitNull && numeric > clear && exact > numeric);
    }
}
