// LibreSolvE.GUI/ViewModels/EquationsViewModel.cs
using System;
using System.Linq;

namespace LibreSolvE.GUI.ViewModels
{
    public class EquationsViewModel : ViewModelBase
    {
        private string _equationText = "";
        public string EquationText
        {
            get => _equationText;
            set
            {
                if (SetProperty(ref _equationText, value))
                {
                    int lines = value.AsSpan().Count('\n') + 1;
                    if (lines != _lines)
                    {
                        _lines = lines;
                        _lineNumbers = string.Join("\n", Enumerable.Range(1, lines));
                        OnPropertyChanged(nameof(LineNumbersText));
                    }
                    OnPropertyChanged(nameof(LineCountSummary));
                }
            }
        }

        private int _lines = 1;
        private string _lineNumbers = "1";
        public string LineNumbersText => _lineNumbers;

        public string LineCountSummary
        {
            get
            {
                int lines = string.IsNullOrEmpty(_equationText) ? 0 : _lines;
                return lines == 1 ? "1 line" : $"{lines} lines";
            }
        }
    }
}
