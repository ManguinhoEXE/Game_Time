using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace GameLauncher.UI.Wpf.ViewModels
{
    public class NavigationItem : INotifyPropertyChanged
    {
        private string _name = string.Empty;
        private string _shortName = string.Empty;
        private string _icon = string.Empty;
        private bool _isActive;

        public string Name
        {
            get => _name;
            set { _name = value; OnPropertyChanged(); }
        }

        public string ShortName
        {
            get => _shortName;
            set { _shortName = value; OnPropertyChanged(); }
        }

        public string Icon
        {
            get => _icon;
            set { _icon = value; OnPropertyChanged(); }
        }

        public bool IsActive
        {
            get => _isActive;
            set { _isActive = value; OnPropertyChanged(); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    public class MainViewModel : INotifyPropertyChanged
    {
        public ObservableCollection<NavigationItem> NavigationItems { get; } = new ObservableCollection<NavigationItem>();

        private int _selectedIndex;

        public MainViewModel()
        {
            NavigationItems.Add(new NavigationItem { Name = "Biblioteca de Juegos", ShortName = "Biblioteca", Icon = "📚", IsActive = true });
            NavigationItems.Add(new NavigationItem { Name = "Ajustes del Sistema", ShortName = "Ajustes", Icon = "⚙", IsActive = false });
            NavigationItems.Add(new NavigationItem { Name = "Salir de Aplicación", ShortName = "Salir", Icon = "❌", IsActive = false });

            _selectedIndex = 0;
        }

        public void NavigateNext()
        {
            SetSelectedIndex((_selectedIndex + 1) % NavigationItems.Count);
        }

        public void NavigatePrevious()
        {
            SetSelectedIndex((_selectedIndex - 1 + NavigationItems.Count) % NavigationItems.Count);
        }

        public void SetSelectedIndex(int index)
        {
            if (index < 0 || index >= NavigationItems.Count) return;

            NavigationItems[_selectedIndex].IsActive = false;
            _selectedIndex = index;
            NavigationItems[_selectedIndex].IsActive = true;

            OnPropertyChanged(nameof(SelectedIndex));
        }

        public int SelectedIndex => _selectedIndex;

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
