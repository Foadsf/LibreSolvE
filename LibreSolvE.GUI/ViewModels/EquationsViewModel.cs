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
                    OnPropertyChanged(nameof(LineNumbersText));
                    OnPropertyChanged(nameof(LineCountSummary));
                }
            }
        }

        public string LineNumbersText
        {
            get
            {
                int lines = string.IsNullOrEmpty(_equationText)
                    ? 1
                    : _equationText.Count(c => c == '\n') + 1;
                return string.Join("\n", Enumerable.Range(1, Math.Max(lines, 18)));
            }
        }

        public string LineCountSummary
        {
            get
            {
                int lines = string.IsNullOrEmpty(_equationText) ? 0 : _equationText.Count(c => c == '\n') + 1;
                return $"{lines} lines  |  F2 Solve";
            }
        }
    }
}
