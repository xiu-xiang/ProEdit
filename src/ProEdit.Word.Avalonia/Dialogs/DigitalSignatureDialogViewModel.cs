using System.Globalization;
using System.Reactive;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Text;
using ProEdit.OpenXml.Signatures;
using ReactiveUI;

namespace ProEdit.Word.Avalonia;

/// <summary>
/// “数字签名”对话框视图模型：展示验证状态、覆盖范围、证书链与签名时间；
/// 点击“使用证书签名…”后关闭窗口并由宿主收集证书并执行签名。
/// </summary>
public sealed class DigitalSignatureDialogViewModel : ReactiveObject
{
    private bool _signRequested;

    public DigitalSignatureDialogViewModel(
        string documentPath,
        PackageSignatureInfo info,
        bool isDocumentEncrypted,
        bool signatureInvalidated)
    {
        ArgumentNullException.ThrowIfNull(info);
        DocumentPath = documentPath ?? string.Empty;
        Info = info;
        IsDocumentEncrypted = isDocumentEncrypted;
        StatusText = BuildStatusText(info);
        DetailText = BuildDetailText(info, signatureInvalidated);
        Note = BuildNote(info, isDocumentEncrypted, signatureInvalidated);
        CanSign = !isDocumentEncrypted;
        SignCommand = ReactiveCommand.CreateFromTask(SignAsync, Observable.Return(CanSign));
        CloseCommand = ReactiveCommand.CreateFromTask(CloseAsync);
    }

    public string Title => "数字签名";

    public string DocumentPath { get; }

    public PackageSignatureInfo Info { get; }

    public bool IsDocumentEncrypted { get; }

    public string StatusText { get; }

    public string DetailText { get; }

    public string Note { get; }

    public bool CanSign { get; }

    public bool SignRequested => _signRequested;

    public ReactiveCommand<Unit, Unit> SignCommand { get; }

    public ReactiveCommand<Unit, Unit> CloseCommand { get; }

    public Interaction<Unit, Unit> CloseRequested { get; } = new();

    private async Task SignAsync()
    {
        _signRequested = true;
        await CloseRequested.Handle(Unit.Default).ToTask().ConfigureAwait(true);
    }

    private async Task CloseAsync()
    {
        _signRequested = false;
        await CloseRequested.Handle(Unit.Default).ToTask().ConfigureAwait(true);
    }

    private static string BuildStatusText(PackageSignatureInfo info)
    {
        return info.Status switch
        {
            PackageSignatureStatus.NotSigned => "未签名：文档不包含数字签名。",
            PackageSignatureStatus.Valid => "签名有效：签名值、部件摘要与证书链均验证通过。",
            PackageSignatureStatus.UntrustedCertificate => "签名值有效，但证书链不受当前系统/宿主信任。",
            PackageSignatureStatus.Invalid => "签名无效：部件摘要或签名值不匹配。",
            PackageSignatureStatus.Unsupported => "无法验证：" + (info.FailureReason ?? "使用了不受支持的签名格式或算法。"),
            PackageSignatureStatus.Malformed => "签名结构损坏，无法验证：" + (info.FailureReason ?? "未知错误。"),
            _ => info.FailureReason ?? "未知签名状态。"
        };
    }

    private static string BuildDetailText(PackageSignatureInfo info, bool signatureInvalidated)
    {
        var builder = new StringBuilder();
        builder.AppendLine("状态：" + info.Status);
        builder.AppendLine("签名者：" + (info.SignerSubject ?? "（无）"));
        builder.AppendLine("证书指纹：" + (info.SignerThumbprint ?? "（无）"));
        builder.AppendLine("签名时间：" + (info.SigningTime is { } time
            ? time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            : "（未记录）"));
        builder.AppendLine("签名算法：" + (info.SignatureMethod ?? "（无）"));
        builder.AppendLine("覆盖范围：" + FormatCoverage(info));
        if (info.CoveredParts.Count > 0)
        {
            builder.AppendLine("已覆盖部件：" + string.Join("，", info.CoveredParts));
        }

        if (info.UncoveredParts.Count > 0)
        {
            builder.AppendLine("未覆盖部件：" + string.Join("，", info.UncoveredParts));
        }

        if (info.HasSignature)
        {
            builder.AppendLine("证书链：" + (info.IsCertificateChainTrusted
                ? "受当前系统/宿主信任"
                : info.ChainStatusText ?? "不受信任"));
            if (!string.IsNullOrWhiteSpace(info.FailureReason))
            {
                builder.AppendLine("原因：" + info.FailureReason);
            }
        }

        if (signatureInvalidated)
        {
            builder.AppendLine("注意：文档在加载后已被修改，原数字签名已失效。");
        }

        return builder.ToString().TrimEnd();
    }

    private static string FormatCoverage(PackageSignatureInfo info)
    {
        return info.Coverage switch
        {
            PackageSignatureCoverage.Complete => $"完整覆盖全部可签名部件（{info.CoveredParts.Count} 个）",
            PackageSignatureCoverage.Partial => $"部分覆盖（已覆盖 {info.CoveredParts.Count} 个，未覆盖 {info.UncoveredParts.Count} 个）",
            _ => "无覆盖部件"
        };
    }

    private static string BuildNote(PackageSignatureInfo info, bool isDocumentEncrypted, bool signatureInvalidated)
    {
        if (isDocumentEncrypted)
        {
            return "当前文档受密码加密，无法在未解密状态下验证或写入数字签名；请先移除文档密码并保存。";
        }

        if (signatureInvalidated)
        {
            return "文档修改后原数字签名不再可信；保存时会移除原签名，需要本次对话显式重新签名。";
        }

        if (info.Status == PackageSignatureStatus.Valid)
        {
            return "再次签名会替换现有签名；签名过程会调用所选证书的私钥，但不会自动调用或保存用户证书。";
        }

        return "签名仅在您显式选择证书后执行，不自动使用系统证书或私钥；保存修改后的文档会移除旧签名。";
    }
}
