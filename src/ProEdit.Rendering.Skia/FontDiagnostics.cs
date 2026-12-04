namespace ProEdit.Rendering.Skia;

/// <summary>请求字体不可用或被替换时记录实际使用的字体，供诊断与测试断言。</summary>
public readonly record struct FontSubstitutionInfo(string RequestedFamily, string ResolvedFamily);

/// <summary>字体链中没有任何字体包含该字符时记录缺失码位。</summary>
public readonly record struct FontGlyphFallbackFailure(string RequestedFamily, int Codepoint);
