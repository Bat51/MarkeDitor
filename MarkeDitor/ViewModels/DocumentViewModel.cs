using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.ComponentModel;
using MarkeDitor.Services;

namespace MarkeDitor.ViewModels;

/// <summary>
/// One open document. It owns its <see cref="TextDocument"/>, so switching
/// tabs swaps the editor's document instead of reloading text: the undo
/// history, caret and scroll position of every tab survive.
/// </summary>
public partial class DocumentViewModel : ObservableObject
{
    private bool _forcedDirty;
    private bool _isDirty;
    private string? _filePath;

    public DocumentViewModel(string text = "", string? filePath = null,
        TextFileFormat? format = null, FileStamp? stamp = null)
    {
        Document = new TextDocument(text);
        Document.UndoStack.MarkAsOriginalFile();
        Document.UndoStack.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UndoStack.IsOriginalFile)) RefreshDirty();
        };
        _filePath = filePath;
        _fileName = filePath != null ? Path.GetFileName(filePath) : "Untitled";
        _format = format ?? TextFileFormat.Utf8;
        Stamp = stamp;
    }

    public TextDocument Document { get; }

    /// <summary>Identifies this document's crash-recovery snapshot.</summary>
    public string RecoveryId { get; init; } = Guid.NewGuid().ToString();

    public string Text => Document.Text;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    private string _fileName;

    [ObservableProperty]
    private TextFileFormat _format;

    public string? FilePath
    {
        get => _filePath;
        set
        {
            if (!SetProperty(ref _filePath, value)) return;
            if (value != null) FileName = Path.GetFileName(value);
        }
    }

    /// <summary>State of the file on disk when it was last read or written.</summary>
    public FileStamp? Stamp { get; set; }

    // View state restored when the tab becomes active again.
    public int CaretOffset { get; set; }
    public double ScrollX { get; set; }
    public double ScrollY { get; set; }

    /// <summary>
    /// True when the text differs from what is on disk. Derived from the
    /// undo stack, so undoing back to the saved state clears it.
    /// </summary>
    public bool IsDirty
    {
        get => _isDirty;
        private set
        {
            if (SetProperty(ref _isDirty, value))
                OnPropertyChanged(nameof(DisplayName));
        }
    }

    public string DisplayName => IsDirty ? $"{FileName} *" : FileName;

    /// <summary>The current text is what the file on disk contains.</summary>
    public void MarkSaved()
    {
        _forcedDirty = false;
        Document.UndoStack.MarkAsOriginalFile();
        RefreshDirty();
    }

    /// <summary>
    /// Dirty regardless of the undo stack: a recovered snapshot, or a save
    /// that failed after the stack was already marked.
    /// </summary>
    public void MarkDirty()
    {
        _forcedDirty = true;
        RefreshDirty();
    }

    private void RefreshDirty() =>
        IsDirty = _forcedDirty || !Document.UndoStack.IsOriginalFile;
}
