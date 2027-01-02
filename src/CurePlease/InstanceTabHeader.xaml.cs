using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;

namespace CurePlease
{
    /// <summary>The header of one healer's tab: status dot, name, job and status, close button.</summary>
    public partial class InstanceTabHeader : UserControl
    {
        public InstanceTabHeader(bool canClose)
        {
            InitializeComponent();
            CloseButton.Visibility = canClose ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>The close button was pressed.</summary>
        public event Action CloseRequested;

        public void Update(string name, string job, HealerStatus status)
        {
            NameText.Text = name;
            DetailText.Text = string.IsNullOrEmpty(job) ? status.Label : job + " · " + status.Label;
            StatusDot.SetResourceReference(Shape.FillProperty, status.BrushKey);
            ToolTip = status.Message.Length > 0 ? status.Message : null;
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            CloseRequested?.Invoke();
        }
    }
}
