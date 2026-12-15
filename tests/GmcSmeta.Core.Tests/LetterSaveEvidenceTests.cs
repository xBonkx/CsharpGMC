using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class LetterSaveEvidenceTests
{
    [Theory]
    [InlineData("exact", true)]
    [InlineData("mismatch", false)]
    [InlineData("empty", false)]
    [InlineData("null", false)]
    [InlineData("wrong-column", false)]
    [InlineData("wrong-type", false)]
    [InlineData("extra-row", false)]
    [InlineData("late-result", false)]
    public void LetterSaveRequiresSinglePositiveExactAfterImage(string shape, bool matches)
    {
        using var proof = new DataTable();
        proof.Columns.Add(shape == "wrong-column" ? "unrelated" : "letter_after_image",
            shape == "wrong-type" ? typeof(int) : typeof(bool));
        if (shape != "empty")
        {
            object value = shape switch
            {
                "wrong-type" => 1,
                "null" => DBNull.Value,
                "mismatch" => false,
                _ => true,
            };
            proof.Rows.Add(value);
        }
        if (shape == "extra-row") proof.Rows.Add(true);
        using var late = new DataTable();
        late.Columns.Add("unrelated", typeof(bool));
        late.Rows.Add(true);
        using var reader = new DataTableReader(shape == "late-result" ? [proof, late] : [proof]);
        Assert.Equal(matches, SqlServerLetters.HasExactLetterAfterImage(reader));
    }
}
