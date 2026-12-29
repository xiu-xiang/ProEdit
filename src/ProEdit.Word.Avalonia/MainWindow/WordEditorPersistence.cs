using ProEdit.Word.Editor.Recovery;
using ProEdit.Word.Editor.Storage;

namespace ProEdit.Word.Avalonia;

// 集中装配默认文件存储，编辑视图只消费存储契约和文档服务。
internal sealed class WordEditorPersistence(IDocumentStorage storage, IDocumentRecoveryStore recoveryStore)
{
    public IDocumentStorage Storage { get; } = storage;
    public DocxDocumentFileService Docx { get; } = new(storage);
    public DocumentSignatureService Signatures { get; } = new(storage);
    public IDocumentRecoveryStore Recovery { get; } = recoveryStore;

    public static WordEditorPersistence CreateLocal()
    {
        return new WordEditorPersistence(
            new FileDocumentStorage(), new FileDocumentRecoveryStore(DocumentRecoveryPaths.DefaultRoot));
    }
}
