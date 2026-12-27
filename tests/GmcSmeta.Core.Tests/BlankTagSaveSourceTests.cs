using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class BlankTagSaveSourceTests
{
    [Theory]
    [InlineData(0,0,false)]
    [InlineData(1,0,true)]
    [InlineData(120,0,true)]
    [InlineData(121,0,false)]
    [InlineData(1,16000,true)]
    [InlineData(1,16001,false)]
    public void PureTagTextValidationMatchesNativePreparation(int nameLength,int noteLength,bool accepted)
    {
        var tag=new SqlServerWorkspaceNavigation.TagEntry(0,"",new string('X',nameLength),"{}",new string('N',noteLength),0,0);
        Assert.Equal(accepted,WorkspaceReferencePolicy.HasValidTagText(tag.Name,tag.Note));
        if(accepted)
            Assert.Equal(WorkspaceReferencePolicy.NormalizeRules(tag.Rules),WorkspaceReferencePolicy.PrepareTag(tag));
        else
            Assert.Throws<ArgumentException>(()=>WorkspaceReferencePolicy.PrepareTag(tag));
    }

    [Fact]
    public void TagTextKeepsOriginalRawBoundsAndUiMayUseItsExistingTrimmedName()
    {
        var padded=" "+new string('X',120)+" ";
        Assert.False(WorkspaceReferencePolicy.HasValidTagText("   ",""));
        Assert.False(WorkspaceReferencePolicy.HasValidTagText(padded,""));
        Assert.True(WorkspaceReferencePolicy.HasValidTagText(padded.Trim(),""));
        Assert.Throws<ArgumentException>(()=>WorkspaceReferencePolicy.PrepareTag(
            new SqlServerWorkspaceNavigation.TagEntry(0,"",padded,"{}","",0,0)));
        Assert.Equal(WorkspaceReferencePolicy.NormalizeRules("{}"),WorkspaceReferencePolicy.PrepareTag(
            new SqlServerWorkspaceNavigation.TagEntry(0,"",padded.Trim(),"{}","",0,0)));
    }

    [Fact]
    public void NewTagButtonAndSaveShareTextGateBeforeAnyScopedOperationWithoutChangingExistingTagRights()
    {
        var source=AppResourceSource.ReadSource("WorkspaceReferenceWindows.cs");
        var tags=source[source.IndexOf("public sealed class TagsWindow",StringComparison.Ordinal)..];
        Assert.Contains("_editingId != 0 || WorkspaceReferencePolicy.HasValidTagText(_name.Text.Trim(), _note.Text);",tags);
        Assert.Contains("_saveButton.IsEnabled = editable && TagDraftTextValid();",tags);
        Assert.Contains("var editable = !pending && _scopedBasis is not null;",tags);
        var dirty=tags[tags.IndexOf("void MarkDirty()",StringComparison.Ordinal)..
            tags.IndexOf("var scroll = new ScrollViewer",tags.IndexOf("void MarkDirty()",StringComparison.Ordinal),StringComparison.Ordinal)];
        Assert.Contains("UpdateScopedControls();",dirty);
        Assert.Contains("_name.TextChanged",dirty);
        Assert.Contains("_note.TextChanged",dirty);
        var reset=tags[tags.IndexOf("private void ResetTagDraft()",StringComparison.Ordinal)..
            tags.IndexOf("private async Task SaveAsync()",StringComparison.Ordinal)];
        Assert.Contains("_editingId = 0; _name.Clear(); _note.Clear();",reset);
        Assert.Contains("UpdateScopedControls();",reset);
        var save=tags[tags.IndexOf("private async Task SaveAsync()",StringComparison.Ordinal)..
            tags.IndexOf("private async Task UndoScopedNoteAsync()",StringComparison.Ordinal)];
        var guard=save.IndexOf("if (_scopedNonce is not null && !TagDraftTextValid())",StringComparison.Ordinal);
        var lease=save.IndexOf("_operation.TryEnter(this)",StringComparison.Ordinal);
        var create=save.IndexOf("SqlTagUpdateCommand.CreateNew(",StringComparison.Ordinal);
        Assert.True(guard>=0&&lease>guard&&create>lease);
        Assert.Contains("UpdateScopedControls();",save[guard..lease]);
        Assert.Contains("return;",save[guard..lease]);
        Assert.Contains("!RequireRevision()",save);
        Assert.Contains("_name.Text.Trim(), rules, _note.Text",save);
        // Existing note-only raw name/rules are intentionally not subjected
        // to the new-draft validation gate.
        Assert.Contains("old is not null && _name.Text == old.Name && KeepsVisibleTagRules(old.Rules)",save);
        Assert.Contains("SqlTagUpdateCommand.CreateNote(",save);
        Assert.Contains("if (_pendingTag is null) _scopedBasis = null;",save);
        Assert.Contains("await ResolveScopedTagAsync(pending)",tags);
    }
}
