using System.IO;
using System.Windows;
using TweakHub.Localization;
using TweakHub.Models;
using TweakHub.Services;

namespace TweakHub.Views.Dialogs;

public partial class ScriptEditorDialog : Window
{
    private readonly CustomScript _script;

    public CustomScript? Result { get; private set; }

    public ScriptEditorDialog(CustomScript script, bool isNew)
    {
        InitializeComponent();
        _script = script;
        Title = HeadingText.Text = L.Get(isNew ? "Scripts:CreateCustomScript" : "Scripts:EditCustomScript");
        SaveButton.Content = L.Get(isNew ? "Scripts:Create" : "Scripts:Save");
        NameTextBox.Text = script.Name;
        RunLabelTextBox.Text = script.RunLabel;
        DescriptionTextBox.Text = script.Description;
        PowerShellRadio.IsChecked = script.Language == ScriptLanguage.PowerShell;
        CmdRadio.IsChecked = script.Language == ScriptLanguage.Cmd;
        AdminCheckBox.IsChecked = script.RequiresAdministrator;
        // Store build: the user's own scripts never get administrator rights.
        if (StoreDistribution.IsStoreBuild) AdminCheckBox.Visibility = Visibility.Collapsed;
        ContentTextBox.Text = script.Content;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!IsVisible) return;
        var edited = new CustomScript
        {
            Id = _script.Id,
            Name = NameTextBox.Text,
            RunLabel = RunLabelTextBox.Text,
            Description = DescriptionTextBox.Text,
            Language = PowerShellRadio.IsChecked == true ? ScriptLanguage.PowerShell : ScriptLanguage.Cmd,
            Content = ContentTextBox.Text,
            RequiresAdministrator = AdminCheckBox.IsChecked == true,
            IsFavorite = _script.IsFavorite
        };
        try
        {
            // Same rules as profile import, so anything saved here can be exported and imported again.
            UserDataService.ValidateCustomScript(edited);
        }
        catch (InvalidDataException)
        {
            ValidationText.Text = L.Get(edited.Name.Length == 0 ? "Scripts:NameRequired" : "Scripts:InvalidScript");
            return;
        }

        Result = edited;
        DialogResult = true;
    }
}
