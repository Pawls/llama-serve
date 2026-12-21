// The tray's dialog for changing a model's settings before it loads, shown by a click on a model while "Choose settings
// before loading" is ticked. The model finder page has the same one in HTML. It works with the front door off.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

sealed class LoadSettingsDialog : Form
{
    public enum Choice { Cancel, LoadOnce, Save, Restore }

    static readonly Color ChangedColor = Color.FromArgb(0xB4, 0x53, 0x09);

    // One setting: its catalog row and the controls that show it.
    sealed class Line
    {
        public Dictionary<string, object> Row;
        public Label Name, Note;
        public Control Field;
        public Button Reset;

        public object Read()
        {
            var box = Field as CheckBox;
            return box != null ? (object)box.Checked : LoadSettings.FromText(Row, Field.Text);
        }

        public void Show(object value)
        {
            var box = Field as CheckBox;
            if (box != null) box.Checked = value is bool && (bool)value;
            else if (value == null && Field is ComboBox) ((ComboBox)Field).SelectedIndex = -1;   // Text = "" keeps a DropDownList's selection
            else Field.Text = value == null ? "" : LoadSettings.Text(value);
        }
    }

    readonly object[] rows;
    readonly List<Line> lines = new List<Line>();
    readonly Label problem;
    readonly Button loadButton, saveButton, restoreButton;
    readonly ToolTip tips = new ToolTip { AutoPopDelay = 20000 };
    readonly bool hasSaved;
    int tableRow;   // the next free one while the table is filled

    public Choice Chosen { get; private set; }
    public Dictionary<string, object> Settings { get; private set; }   // the checked set for LoadOnce and Save

    // `start` is the set the fields open with, over the built-in values; `saved` whether the model has a saved one.
    public LoadSettingsDialog(string model, object[] rows, Dictionary<string, object> start, bool saved)
    {
        this.rows = rows;
        hasSaved = saved;
        Text = "Settings of " + model;
        Font = SystemFonts.MessageBoxFont;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(680, 640);
        MinimumSize = new Size(560, 400);

        var table = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, Padding = new Padding(10, 6, 10, 6) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        List<Dictionary<string, object>> all = rows.Cast<Dictionary<string, object>>().ToList();
        foreach (Dictionary<string, object> row in all.Where(IsCommon)) AddLine(table, row);
        if (all.Any(row => !IsCommon(row)))
        {
            var heading = new Label { Text = "More settings", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 14, 3, 4) };
            table.Controls.Add(heading, 0, tableRow++);
            table.SetColumnSpan(heading, 4);
            foreach (Dictionary<string, object> row in all.Where(row => !IsCommon(row))) AddLine(table, row);
        }
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroll.Controls.Add(table);

        loadButton = Button("Load once", Choice.LoadOnce, "Load the model with these settings, this time only");
        saveButton = Button("Save as default", Choice.Save, "Use these every time this model loads. Does not load it now.");
        restoreButton = Button("Restore defaults", Choice.Restore, "Go back to the settings llama-serve ships with");
        var cancelButton = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8) };
        buttons.Controls.AddRange(new Control[] { loadButton, saveButton, restoreButton, cancelButton });
        problem = new Label { Dock = DockStyle.Bottom, AutoSize = false, Height = Font.Height * 2 + 6, Padding = new Padding(12, 4, 12, 0), ForeColor = Color.Firebrick };

        Controls.Add(scroll);
        Controls.Add(problem);
        Controls.Add(buttons);
        AcceptButton = loadButton;
        CancelButton = cancelButton;
        foreach (Line line in lines)
        {
            object value;
            line.Show(start.TryGetValue((string)line.Row["key"], out value) ? value : line.Row["value"]);
        }
        Changed();
    }

    static bool IsCommon(Dictionary<string, object> row) { return row.ContainsKey("common") && true.Equals(row["common"]); }

    Button Button(string text, Choice choice, string tip)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += (s, e) => Finish(choice);
        tips.SetToolTip(button, tip);
        return button;
    }

    void AddLine(TableLayoutPanel table, Dictionary<string, object> row)
    {
        var line = new Line { Row = row };
        line.Name = new Label { Text = (string)row["label"], AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 12, 3) };
        string type = (string)row["type"];
        if (type == "switch")
        {
            var box = new CheckBox { AutoSize = true, Anchor = AnchorStyles.Left };
            box.CheckedChanged += (s, e) => Changed();
            line.Field = box;
        }
        else if (type == "choice")
        {
            var list = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            list.Items.AddRange(((IEnumerable<object>)row["options"]).Select(LoadSettings.Text).ToArray());
            list.SelectedIndexChanged += (s, e) => Changed();
            list.MouseWheel += (s, e) => { if (!list.DroppedDown) ((HandledMouseEventArgs)e).Handled = true; };   // scrolling the dialog must not change a value
            line.Field = list;
        }
        else
        {
            var text = new TextBox { Dock = DockStyle.Fill };
            text.TextChanged += (s, e) => Changed();
            line.Field = text;
        }
        line.Field.AccessibleName = line.Name.Text;
        line.Note = new Label { AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = SystemColors.GrayText, Margin = new Padding(8, 6, 3, 3) };
        line.Reset = new Button { Text = "Reset", AutoSize = true, Margin = new Padding(3, 1, 3, 1), AccessibleName = "Reset " + line.Name.Text };
        line.Reset.Click += (s, e) => line.Show(row["value"]);
        if (row.ContainsKey("hint"))
            foreach (Control control in new Control[] { line.Name, line.Field }) tips.SetToolTip(control, (string)row["hint"]);
        // Each in its own cell: a hidden Reset button would otherwise let the next row move up into its place.
        var cells = new[] { line.Name, line.Field, line.Note, line.Reset };
        for (int column = 0; column < cells.Length; column++) table.Controls.Add(cells[column], column, tableRow);
        tableRow++;
        lines.Add(line);
    }

    // The fields as a checked set, with the first thing wrong in `error`. An empty field is the built-in value.
    Dictionary<string, object> ReadFields(out string error)
    {
        Dictionary<string, object> given = lines.Where(line => line.Read() != null).ToDictionary(line => (string)line.Row["key"], line => line.Read());
        SettingsCheck check = LoadSettings.Check(rows, given);
        error = check.Error;
        return check.Settings;
    }

    void Changed()
    {
        if (problem == null) return;   // the fields are still being filled
        string error;
        Dictionary<string, object> settings = ReadFields(out error);
        foreach (Line line in lines)
        {
            object value = line.Read();
            bool differs = value != null && !LoadSettings.SameValue(value, line.Row["value"]);
            line.Name.ForeColor = differs ? ChangedColor : SystemColors.ControlText;
            line.Note.Text = differs ? "built-in " + (line.Row["value"] == null ? "engine default" : LoadSettings.Text(line.Row["value"])) : "";
            line.Reset.Visible = differs;
        }
        problem.Text = error ?? "";
        loadButton.Enabled = saveButton.Enabled = error == null;
        restoreButton.Enabled = hasSaved || error != null || settings.Count > 0;
    }

    void Finish(Choice choice)
    {
        if (choice == Choice.Restore && !hasSaved)
        {
            foreach (Line line in lines) line.Show(line.Row["value"]);
            return;
        }
        string error;
        Settings = choice == Choice.Restore ? new Dictionary<string, object>() : ReadFields(out error);
        if (Settings == null) return;
        Chosen = choice;
        DialogResult = DialogResult.OK;
    }
}
