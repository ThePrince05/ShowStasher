using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ShowStasher.MVVM.Models
{
    public partial class PreviewItem : ObservableObject
    {
        [ObservableProperty]
        private string name = "";

        [ObservableProperty]
        private string? originalName;

        [ObservableProperty]
        private string? renamedName;

        [ObservableProperty]
        private string sourcePath = "";

        [ObservableProperty]
        private bool isFolder;

        [ObservableProperty]
        private string destinationPath = "";

        [ObservableProperty]
        private bool isFile;

        [ObservableProperty]
        private bool isChecked = true;

        [ObservableProperty]
        private bool showCheckbox;

        [ObservableProperty]
        private PreviewItem? parent;

        public ObservableCollection<PreviewItem> Children { get; set; } = new();

        private bool _isUpdatingCheckedState;

        partial void OnIsCheckedChanged(bool value)
        {
            if (_isUpdatingCheckedState) return;

            _isUpdatingCheckedState = true;
            try
            {
                if (IsFolder)
                {
                    SetChildrenChecked(this, value);
                }

                UpdateParentCheckedState(this);
            }
            finally
            {
                _isUpdatingCheckedState = false;
            }
        }

        private void SetChildrenChecked(PreviewItem node, bool isCheckedValue)
        {
            foreach (var child in node.Children)
            {
                child._isUpdatingCheckedState = true;
                try
                {
                    child.IsChecked = isCheckedValue;
                    if (child.Children.Count > 0)
                    {
                        SetChildrenChecked(child, isCheckedValue);
                    }
                }
                finally
                {
                    child._isUpdatingCheckedState = false;
                }
            }
        }

        private void UpdateParentCheckedState(PreviewItem node)
        {
            var p = node.Parent;
            if (p == null) return;

            p._isUpdatingCheckedState = true;
            try
            {
                bool allChecked = p.Children.All(c => c.IsChecked);
                p.IsChecked = allChecked;
            }
            finally
            {
                p._isUpdatingCheckedState = false;
            }

            UpdateParentCheckedState(p);
        }
    }
}
