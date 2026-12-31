using System;
using Avalonia.Markup.Xaml;

namespace ByteHop.Localization;

/// <summary>
/// <c>{l:T 'Geräte'}</c> in a view: the text in the current language. Views are built again when the language
/// changes, so a plain value is enough.
/// </summary>
public sealed class TExtension : MarkupExtension
{
    public TExtension(string text) => Text = text;

    public string Text { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.T(Text);
}
