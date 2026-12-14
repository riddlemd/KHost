using System.Linq.Expressions;
using Microsoft.AspNetCore.Components.Forms;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>"There is already a … called …", said under a dialog's Name box before anything is saved,
/// as "Name is required" is.</summary>
/// <remarks>Asked at Save (the names live in the store, and a form's own checks cannot wait for it),
/// and kept until the name is changed, so Save stays refused for that name without asking again.
/// The store's own refusal stays behind it, for a name another console took a moment ago.</remarks>
internal sealed class NameTakenMessage
{
    private readonly EditContext _context;
    private readonly FieldIdentifier _field;
    private readonly ValidationMessageStore _messages;

    public NameTakenMessage(EditContext context, Expression<Func<string>> name)
    {
        _context = context;
        _field = FieldIdentifier.Create(name);
        _messages = new ValidationMessageStore(context);
        context.OnFieldChanged += (_, changed) =>
        {
            if (changed.FieldIdentifier.Equals(_field))
                _messages.Clear();
        };
    }

    /// <summary>Says <paramref name="message"/> under the name, or nothing when it is null; true when said.</summary>
    public bool Show(string? message)
    {
        _messages.Clear();
        if (message is not null)
            _messages.Add(_field, message);

        _context.NotifyValidationStateChanged();
        return message is not null;
    }
}
