using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CurePlease.Settings.Pages
{
    public partial class BuffPriorityPage : UserControl
    {
        private Point _dragStart;
        private BuffPriorityRow _draggedRow;

        public BuffPriorityPage()
        {
            InitializeComponent();
            DataContextChanged += (sender, e) => (e.NewValue as BuffPriorityEditModel)?.Refresh();
        }

        private void PriorityGrid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _dragStart = e.GetPosition(PriorityGrid);
            _draggedRow = FindVisualParent<DataGridRow>(e.OriginalSource as DependencyObject)?.Item as BuffPriorityRow;
        }

        private void PriorityGrid_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_draggedRow == null || e.LeftButton != MouseButtonState.Pressed)
            {
                return;
            }

            Point current = e.GetPosition(PriorityGrid);
            if (System.Math.Abs(current.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
                && System.Math.Abs(current.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            BuffPriorityRow row = _draggedRow;
            _draggedRow = null;
            DragDrop.DoDragDrop(PriorityGrid, new DataObject(typeof(BuffPriorityRow), row), DragDropEffects.Move);
        }

        private void PriorityGrid_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(typeof(BuffPriorityRow)) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        }

        private void PriorityGrid_Drop(object sender, DragEventArgs e)
        {
            if (!(e.Data.GetData(typeof(BuffPriorityRow)) is BuffPriorityRow source)
                || !(DataContext is BuffPriorityEditModel model))
            {
                return;
            }

            BuffPriorityRow target = FindVisualParent<DataGridRow>(e.OriginalSource as DependencyObject)?.Item as BuffPriorityRow;
            if (target == null && model.Rows.Count > 0)
            {
                target = model.Rows[model.Rows.Count - 1];
            }

            model.Move(source, target);
            PriorityGrid.SelectedItem = source;
            PriorityGrid.ScrollIntoView(source);
            e.Handled = true;
        }

        private static T FindVisualParent<T>(DependencyObject child) where T : DependencyObject
        {
            while (child != null)
            {
                if (child is T parent)
                {
                    return parent;
                }

                child = VisualTreeHelper.GetParent(child);
            }

            return null;
        }
    }
}
