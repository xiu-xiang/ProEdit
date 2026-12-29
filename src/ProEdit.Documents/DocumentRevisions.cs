using System;
using System.Collections.Generic;

namespace ProEdit.Documents;

public enum RevisionKind
{
    Insert,
    Delete,
    MoveFrom,
    MoveTo,
    FormatChange,
    /// <summary>段落级格式修订：拒绝时恢复段落属性、样式与列表信息。</summary>
    ParagraphChange,
    /// <summary>分节修订：拒绝时恢复分节属性与分节符设置。</summary>
    SectionChange
}

public sealed class RevisionFormatSnapshot
{
    public int StartOffset { get; set; }
    public int Length { get; set; }
    public TextStyleProperties? Style { get; set; }
    public string? StyleId { get; set; }

    public RevisionFormatSnapshot Clone()
    {
        return new RevisionFormatSnapshot
        {
            StartOffset = StartOffset,
            Length = Length,
            Style = Style?.Clone(),
            StyleId = StyleId
        };
    }
}

/// <summary>段落格式修订被拒绝时用于恢复的原段落格式。</summary>
public sealed class RevisionParagraphSnapshot
{
    public string? StyleId { get; set; }
    public ParagraphProperties? Properties { get; set; }
    public ListInfo? ListInfo { get; set; }

    public RevisionParagraphSnapshot Clone()
    {
        return new RevisionParagraphSnapshot
        {
            StyleId = StyleId,
            Properties = Properties is null ? null : DocumentClone.CloneParagraphProperties(Properties),
            ListInfo = ListInfo?.Clone()
        };
    }
}

/// <summary>分节修订被拒绝时用于恢复的原分节设置。</summary>
public sealed class RevisionSectionSnapshot
{
    public int SectionIndex { get; set; }
    public SectionProperties? Properties { get; set; }
    public int? BreakSectionIndex { get; set; }
    public SectionBreakType? BreakType { get; set; }
    public SectionProperties? BreakProperties { get; set; }

    public RevisionSectionSnapshot Clone()
    {
        return new RevisionSectionSnapshot
        {
            SectionIndex = SectionIndex,
            Properties = Properties?.Clone(),
            BreakSectionIndex = BreakSectionIndex,
            BreakType = BreakType,
            BreakProperties = BreakProperties?.Clone()
        };
    }
}

public sealed class RevisionInfo
{
    public int? Id { get; set; }
    public RevisionKind Kind { get; set; }
    public string? Author { get; set; }
    public DateTimeOffset? Date { get; set; }
    public string? Name { get; set; }
    /// <summary>格式修订被拒绝时用于恢复的原字符格式，按段内偏移记录。</summary>
    public List<RevisionFormatSnapshot> FormatSnapshots { get; } = new();
    /// <summary>段落格式修订被拒绝时用于恢复的原段落设置。</summary>
    public List<RevisionParagraphSnapshot> ParagraphSnapshots { get; } = new();
    /// <summary>分节修订被拒绝时用于恢复的原分节设置。</summary>
    public List<RevisionSectionSnapshot> SectionSnapshots { get; } = new();

    public RevisionInfo Clone()
    {
        var clone = new RevisionInfo
        {
            Id = Id,
            Kind = Kind,
            Author = Author,
            Date = Date,
            Name = Name
        };

        foreach (var snapshot in FormatSnapshots)
        {
            clone.FormatSnapshots.Add(snapshot.Clone());
        }

        foreach (var snapshot in ParagraphSnapshots)
        {
            clone.ParagraphSnapshots.Add(snapshot.Clone());
        }

        foreach (var snapshot in SectionSnapshots)
        {
            clone.SectionSnapshots.Add(snapshot.Clone());
        }

        return clone;
    }
}

public sealed class DocumentRevisions
{
    private readonly Dictionary<RevisionKey, RevisionInfo> _byKey = new();
    public List<RevisionInfo> Timeline { get; } = new();

    public RevisionInfo AddOrUpdate(RevisionInfo info)
    {
        if (info is null)
        {
            throw new ArgumentNullException(nameof(info));
        }

        if (info.Id.HasValue)
        {
            var key = new RevisionKey(info.Id.Value, info.Kind);
            if (_byKey.TryGetValue(key, out var existing))
            {
                if (string.IsNullOrWhiteSpace(existing.Author))
                {
                    existing.Author = info.Author;
                }

                if (!existing.Date.HasValue)
                {
                    existing.Date = info.Date;
                }

                if (string.IsNullOrWhiteSpace(existing.Name))
                {
                    existing.Name = info.Name;
                }

                return existing;
            }

            var created = info.Clone();
            _byKey[key] = created;
            Timeline.Add(created);
            return created;
        }

        var fallback = info.Clone();
        Timeline.Add(fallback);
        return fallback;
    }

    public void Clear()
    {
        _byKey.Clear();
        Timeline.Clear();
    }

    private readonly record struct RevisionKey(int Id, RevisionKind Kind);
}

public sealed class RevisionStartInline : Inline
{
    public RevisionInfo Revision { get; }

    public RevisionStartInline(RevisionInfo revision)
    {
        Revision = revision ?? throw new ArgumentNullException(nameof(revision));
    }
}

public sealed class RevisionEndInline : Inline
{
    public RevisionKind Kind { get; }
    public int? Id { get; }

    public RevisionEndInline(RevisionKind kind, int? id)
    {
        Kind = kind;
        Id = id;
    }
}

public sealed class RevisionRangeStartInline : Inline
{
    public RevisionInfo Revision { get; }

    public RevisionRangeStartInline(RevisionInfo revision)
    {
        Revision = revision ?? throw new ArgumentNullException(nameof(revision));
    }
}

public sealed class RevisionRangeEndInline : Inline
{
    public RevisionKind Kind { get; }
    public int? Id { get; }

    public RevisionRangeEndInline(RevisionKind kind, int? id)
    {
        Kind = kind;
        Id = id;
    }
}

public sealed class RevisionStartBlock : Block
{
    public RevisionInfo Revision { get; }

    public RevisionStartBlock(RevisionInfo revision)
    {
        Revision = revision ?? throw new ArgumentNullException(nameof(revision));
    }
}

public sealed class RevisionEndBlock : Block
{
    public RevisionKind Kind { get; }
    public int? Id { get; }

    public RevisionEndBlock(RevisionKind kind, int? id)
    {
        Kind = kind;
        Id = id;
    }
}
