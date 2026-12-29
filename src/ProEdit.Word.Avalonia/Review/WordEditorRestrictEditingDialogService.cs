using System.Reactive;
using System.Reactive.Threading.Tasks;
using Avalonia.Controls;
using ProEdit.Documents;
using ProEdit.Editing;

namespace ProEdit.Word.Avalonia;

internal sealed class WordEditorRestrictEditingDialogService : IRestrictEditingDialogService
{
    private readonly Func<Window?> _ownerProvider;

    public WordEditorRestrictEditingDialogService(Func<Window?> ownerProvider)
    {
        _ownerProvider = ownerProvider ?? throw new ArgumentNullException(nameof(ownerProvider));
    }

    public async ValueTask<RestrictEditingRequest?> RequestRestrictEditingAsync(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var owner = _ownerProvider();
        if (owner is null)
        {
            return null;
        }

        var viewModel = new RestrictEditingDialogViewModel(document);
        var dialog = new RestrictEditingDialog { ViewModel = viewModel };
        viewModel.CloseRequested.RegisterHandler(context =>
        {
            context.SetOutput(Unit.Default);
            dialog.Close(viewModel);
        });

        var result = await dialog.ShowDialog<RestrictEditingDialogViewModel?>(owner);
        return result is { Confirmed: true } ? result.CreateRequest() : null;
    }
}
