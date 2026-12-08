using System;
using ProEdit.Documents;

namespace ProEdit.Word.Editor.Editing;

internal static class EditorRevisionHelper
{
    public static RevisionInfo? CreateRevision(Document document, RevisionKind kind)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!document.TrackChangesEnabled)
        {
            return null;
        }

        var author = ResolveAuthor(document);

        var info = new RevisionInfo
        {
            Kind = kind,
            Id = GetNextRevisionId(document.Revisions),
            Author = author,
            Date = DateTimeOffset.UtcNow
        };

        return document.Revisions.AddOrUpdate(info);
    }

    /// <summary>解析当前编辑作者，用于连续输入合并与修订创建。</summary>
    public static string ResolveAuthor(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return string.IsNullOrWhiteSpace(document.RevisionAuthorOverride)
            ? Environment.UserName
            : document.RevisionAuthorOverride;
    }

    private static int GetNextRevisionId(DocumentRevisions revisions)
    {
        var max = 0;
        foreach (var revision in revisions.Timeline)
        {
            if (revision.Id.HasValue && revision.Id.Value > max)
            {
                max = revision.Id.Value;
            }
        }

        return max + 1;
    }
}
