using CommunityToolkit.Mvvm.ComponentModel;
using System.Collections.Generic;
using System.IO;

namespace ShowStasher.MVVM.Models
{
    public enum TransferStatus
    {
        Queued,
        Working,
        Done,
        Skipped,
        Failed
    }

    /// <summary>
    /// Immutable status update raised by the organizer while it works through a batch.
    /// </summary>
    public sealed class FileStatusUpdate
    {
        public FileStatusUpdate(string sourcePath, TransferStatus status, string? message = null)
        {
            SourcePath = sourcePath;
            Status = status;
            Message = message;
        }

        public string SourcePath { get; }
        public TransferStatus Status { get; }
        public string? Message { get; }
    }

    /// <summary>
    /// Summary of one organization run, used for the per-file list and for undo.
    /// </summary>
    public sealed class OrganizationResult
    {
        public int Total { get; set; }
        public List<MoveHistory> Moved { get; } = new();
        public List<string> Skipped { get; } = new();
        public List<string> Failed { get; } = new();
    }

    /// <summary>
    /// A single row in the transfer list shown in the main window.
    /// </summary>
    public partial class TransferFile : ObservableObject
    {
        public TransferFile(string sourcePath)
        {
            SourcePath = sourcePath;
            DisplayName = Path.GetFileName(sourcePath);
        }

        public string SourcePath { get; }
        public string DisplayName { get; }

        [ObservableProperty]
        private TransferStatus status;

        [ObservableProperty]
        private string statusText = "Queued";

        [ObservableProperty]
        private string statusColor = "#94A3B8";

        [ObservableProperty]
        private string? message;

        public void Apply(FileStatusUpdate update)
        {
            Status = update.Status;
            Message = update.Message;

            (StatusText, StatusColor) = update.Status switch
            {
                TransferStatus.Queued => ("Queued", "#94A3B8"),
                TransferStatus.Working => ("Organizing…", "#60A5FA"),
                TransferStatus.Done => ("Done", "#34D399"),
                TransferStatus.Skipped => ("Skipped", "#FBBF24"),
                TransferStatus.Failed => ("Failed", "#F87171"),
                _ => ("Queued", "#94A3B8")
            };
        }
    }
}
