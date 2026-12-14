using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskAssistant.Core.Models;
using DeskAssistant.Extensions;
using DeskAssistant.Models;
using Grpc.Net.Client;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using NLog;
using NotificationGrpcClient;
using System.Collections.ObjectModel;

namespace DeskAssistant.ViewModels
{
    public partial class SettingPageViewModel : ObservableObject, INotifiable
    {
        private static readonly ILogger _logger = LogManager.GetCurrentClassLogger();
        private NotificationService.NotificationServiceClient _grpcClient;
        private readonly NotificationItemExtensions _notificationExtensions = new();

        private bool _notificationIsOn;
        private TimeSpan _notificationTime;
        private TimeSpan _selectedTime;
        private bool _mondayIsChecked = true;
        private bool _tuesdayIsChecked = true;
        private bool _wednesdayIsChecked = true;
        private bool _thursdayIsChecked = true;
        private bool _fridayIsChecked = true;
        private bool _saturdayIsChecked = false;
        private bool _sundayIsChecked = false;

        private GrpcChannel? _serverUrl;

        // gRPC сервер в debug запускается на порту 5000
        private readonly GrpcChannel _grpcChannelDebug = GrpcChannel.ForAddress("http://localhost:5000");
        // gRPC сервер в release запускается на порту 5218
        private readonly GrpcChannel _grpcChannelRelease = GrpcChannel.ForAddress("http://localhost:5218");

        public string ClientId { get; } = "DeskAssistant";
        public const string LunchCheckSettingId = "DeskAssistant_LunchCheck";

        private bool _lunchWeekdayCheckIsOn = true;
        private bool _lunchWeekendCheckIsOn = true;
        private bool _lunchCheckSettingExists;
        private bool _isLoadingLunchCheck = true;
        private TimeSpan _lunchWeekdayTime = TimeSpan.FromHours(15);
        private TimeSpan _lunchWeekendTime = TimeSpan.FromHours(19);
        private const string LunchTimesPrefix = "LunchTimes;";
        private string _lunchCheckBellGlyph = "\uEA8F";
        private SolidColorBrush _lunchCheckBellBrush = new(Colors.Green);

        public string LunchCheckBellGlyph
        {
            get => _lunchCheckBellGlyph;
            private set => SetProperty(ref _lunchCheckBellGlyph, value);
        }

        public SolidColorBrush LunchCheckBellBrush
        {
            get => _lunchCheckBellBrush;
            private set => SetProperty(ref _lunchCheckBellBrush, value);
        }

        public bool LunchWeekdayCheckIsOn
        {
            get => _lunchWeekdayCheckIsOn;
            set
            {
                if (!SetProperty(ref _lunchWeekdayCheckIsOn, value))
                    return;

                UpdateLunchCheckBell();

                if (!_isLoadingLunchCheck)
                    _ = SaveLunchCheckSettingAsync();
            }
        }

        public bool LunchWeekendCheckIsOn
        {
            get => _lunchWeekendCheckIsOn;
            set
            {
                if (!SetProperty(ref _lunchWeekendCheckIsOn, value))
                    return;

                UpdateLunchCheckBell();

                if (!_isLoadingLunchCheck)
                    _ = SaveLunchCheckSettingAsync();
            }
        }

        public TimeSpan LunchWeekdayTime
        {
            get => _lunchWeekdayTime;
            set
            {
                if (!SetProperty(ref _lunchWeekdayTime, value))
                    return;

                if (!_isLoadingLunchCheck)
                    _ = SaveLunchCheckSettingAsync();
            }
        }

        public TimeSpan LunchWeekendTime
        {
            get => _lunchWeekendTime;
            set
            {
                if (!SetProperty(ref _lunchWeekendTime, value))
                    return;

                if (!_isLoadingLunchCheck)
                    _ = SaveLunchCheckSettingAsync();
            }
        }

        [ObservableProperty]
        public partial string NotificationId { get; set; }

        [ObservableProperty]
        public partial Guid TimerId { get; set; }

        public bool NotificationIsOn
        {
            get => _notificationIsOn;
            set
            {
                SettingsChanged = true;
                SetProperty(ref _notificationIsOn, value);
            }
        }
        
        public TimeSpan NotificationTime
        {
            get => _notificationTime;
            set
            {
                SettingsChanged = true;
                SetProperty(ref _notificationTime, value);
                SelectedTime = _notificationTime;
            }
        }

        public TimeSpan SelectedTime
        {
            get => _selectedTime;
            set
            {
                SettingsChanged = true;
                SetProperty(ref _selectedTime, value);
            }
        }

        public bool MondayIsChecked
        {
            get => _mondayIsChecked;
            set
            {
                SettingsChanged = true;
                SetProperty(ref _mondayIsChecked, value);                
            }
        }
        
        public bool TuesdayIsChecked
        {
            get => _tuesdayIsChecked;
            set
            {
                SettingsChanged = true;
                SetProperty(ref _tuesdayIsChecked, value);
            }
        }
        
        public bool WednesdayIsChecked
        {
            get => _wednesdayIsChecked;
            set
            {
                SettingsChanged = true;
                SetProperty(ref _wednesdayIsChecked, value);
            }
        }

        public bool ThursdayIsChecked
        {
            get => _thursdayIsChecked;
            set
            {
                SettingsChanged = true;
                SetProperty(ref _thursdayIsChecked, value);
            }
        }

        public bool FridayIsChecked
        {
            get => _fridayIsChecked;
            set
            {
                SettingsChanged = true;
                SetProperty(ref _fridayIsChecked, value);
            }
        }

        public bool SaturdayIsChecked
        {
            get => _saturdayIsChecked;
            set
            {
                SettingsChanged = true;
                SetProperty(ref _saturdayIsChecked, value);
            }
        }

        public bool SundayIsChecked
        {
            get => _sundayIsChecked;
            set
            {
                SettingsChanged = true;
                SetProperty(ref _sundayIsChecked, value);
            }
        }

        [ObservableProperty]
        public partial bool SaveButtonIsEnabled { get; set; }

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(SaveNotificationSettingsCommand))]
        [NotifyCanExecuteChangedFor(nameof(CancelSettingsChangeCommand))]
        public partial bool SettingsChanged { get; set; }

        [ObservableProperty]
        public partial bool NotificationIsStarted { get; set; }

        [ObservableProperty]
        public partial string NotificationMessageText { get; set; }

        [ObservableProperty]
        public partial SolidColorBrush NotificationMessageBrush { get; set; }

        [ObservableProperty]
        public partial ObservableCollection<NotificationEntity> NotificationCollection { get; set; }

        [ObservableProperty]
        public partial ObservableCollection<NotificationsCollectionModel> NotificationCollectionModel { get; set; }

        [ObservableProperty]
        public partial string SavedNotificationsMessage { get; set; } = string.Empty;

        [ObservableProperty]
        public partial Visibility SavedNotificationsMessageVisibility { get; set; } = Visibility.Collapsed;

        [ObservableProperty]
        public partial Visibility SavedNotificationsListVisibility { get; set; } = Visibility.Visible;

        [ObservableProperty]
        public partial NotificationsCollectionModel NotificationsCollectionModel {  get; set; }

        

        public SettingPageViewModel()
        {
            NotificationCollection = new();
            NotificationCollectionModel = new();

            _grpcClient = GetAppEnvironment();

            _ = GetSettingsFromServerAsync();
            _ = LoadLunchCheckSettingAsync();

            SettingsChanged = false;

            NotificationsCollectionModel = new(_grpcClient);
        }
        


        [RelayCommand(CanExecute = nameof(SettingsChanged))]
        public async Task SaveNotificationSettings()
        {
            SettingsChanged = false;

            await SaveNotificationsInDbAsync();
        }

        [RelayCommand(CanExecute = nameof(SettingsChanged))]
        public async Task CancelSettingsChange()
        {
            ResetSettingsToDefolt();
        }

        [RelayCommand()]
        public async Task DeleteNotification(NotificationsCollectionModel model)
        {
            try
            {
                var request = new NotificationItemId();

                request.ClientId = model.ClientIdModel;
                request.Id = model.NotificationIdModel;

                var response = await _grpcClient.NotificationsDeleteAsync(request);

                if (response.Success)
                {
                    var item = _notificationExtensions.CollectionModelToNotificationEntity(model);

                    NotificationCollectionModel.Remove(model);
                    UpdateSavedNotificationsState();
                    _logger.Error("Уведомление успешно удалено");
                }
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Ошибка при удалении уведомления из БД");
            }
        }

        private async Task SaveNotificationsInDbAsync()
        {
            if (!NotificationIsOn)
            {
                _logger.LogAndNotify(this, "Уведомления отключены, пропускаем сохранение", NotificationType.Warning);
                return;
            }
            try
            {
                NotificationId = $"{NotificationCollection.Count}-{ClientId}_{DateTime.Now:ddMMyyyyHHmmssfff}";
                TimerId = Guid.NewGuid();

                var settings = _notificationExtensions.SettingsToNotificationEntity(this);
                var notificationItem = _notificationExtensions.NotificationEntityToNotificationItem(settings);

                var response = await _grpcClient.NotificationsCreateAsync(notificationItem);

                if (response.Success)
                {
                    _logger.LogAndNotify(this, $"✅ Уведомление {settings.Id} успешно сохранено", NotificationType.Success);

                    // Обновляем локальную коллекцию только при успешном сохранении
                    var notificationEntity = _notificationExtensions.GrpcNotificationItemToNotificationEntity(notificationItem);
                    NotificationCollection.Add(notificationEntity);

                    var notificationModel = NotificationEntityToNotificationCollectionModel(notificationEntity);
                    NotificationCollectionModel.Add(notificationModel);
                    notificationModel.IsInitializing = false;
                    UpdateSavedNotificationsState();
                }

                ResetSettingsToDefolt();
            }
            catch (Exception ex)
            {
                var message = $"{(string.IsNullOrEmpty(ex.InnerException.Message) ? "Ошибка при сохранении уведомления в БД" : ex.InnerException.Message)}";
                _logger.LogAndNotify(this, message, NotificationType.Error);
            }
        }

        public async Task GetSettingsFromServerAsync()
        {
            try
            {
                NotificationCollection.Clear();
                NotificationCollectionModel.Clear();

                var loaded = new List<NotificationGrpcClient.NotificationItem>();

                foreach (var clientId in new[] { ClientId, "DeskAssistant_Tasks" })
                {
                    var request = new NotificationClientIdRequest
                    {
                        ClientId = clientId
                    };

                    var notificationList = await _grpcClient.NotificationsGetSettingsAsync(request);
                    if (!notificationList.Success)
                        continue;

                    loaded.AddRange(notificationList.Notification);
                }

                var sortedNotifications = loaded
                    .Where(item => item.Id != LunchCheckSettingId)
                    .OrderByDescending(item => item.IsEnabled);

                foreach (var notification in sortedNotifications)
                {
                    try
                    {
                        var notificationEntity = _notificationExtensions.GrpcNotificationItemToNotificationEntity(notification);
                        if (!NotificationCollection.Any(item => item.Id == notificationEntity.Id))
                        {
                            NotificationCollection.Add(notificationEntity);
                        }

                        var notificationModel = NotificationEntityToNotificationCollectionModel(notificationEntity);
                        if (!NotificationCollectionModel.Any(item => item.NotificationIdModel == notificationModel.NotificationIdModel))
                        {
                            NotificationCollectionModel.Add(notificationModel);
                        }
                        notificationModel.IsInitializing = false;
                    }
                    catch (Exception ex)
                    {
                        _logger.Error(ex, $"Не удалось показать напоминание {notification.Id}");
                    }
                }

                UpdateSavedNotificationsState();

                _logger.Info($"Загружено сохранённых напоминаний: {NotificationCollectionModel.Count}");
            }
            catch (Exception ex)
            {
                SavedNotificationsListVisibility = Visibility.Collapsed;
                SavedNotificationsMessageVisibility = Visibility.Visible;
                SavedNotificationsMessage = "Не удалось загрузить сохранённые напоминания";
                _logger.Error(ex, "Ошибка загрузки сохранённых напоминаний");
            }
        }
        
        private void UpdateSavedNotificationsState()
        {
            var hasItems = NotificationCollectionModel.Count > 0;
            SavedNotificationsListVisibility = hasItems
                ? Visibility.Visible
                : Visibility.Collapsed;
            SavedNotificationsMessageVisibility = hasItems
                ? Visibility.Collapsed
                : Visibility.Visible;
            SavedNotificationsMessage = hasItems
                ? string.Empty
                : "Нет сохранённых уведомлений";
        }

        private async Task LoadLunchCheckSettingAsync()
        {
            _isLoadingLunchCheck = true;

            try
            {
                var request = new NotificationClientIdRequest
                {
                    ClientId = ClientId
                };

                var notificationList = await _grpcClient.NotificationsGetSettingsAsync(request);
                var lunchSetting = notificationList.Notification.FirstOrDefault(item => item.Id == LunchCheckSettingId);

                _lunchCheckSettingExists = lunchSetting != null;

                var settings = ResolveLunchCheckSettings(lunchSetting?.NotificationTaskId);
                var masterEnabled = lunchSetting == null || bool.Parse(lunchSetting.IsEnabled);
                LunchWeekdayTime = settings.WeekdayTime;
                LunchWeekendTime = settings.WeekendTime;
                LunchWeekdayCheckIsOn = masterEnabled && settings.WeekdayEnabled;
                LunchWeekendCheckIsOn = masterEnabled && settings.WeekendEnabled;
                UpdateLunchCheckBell();
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Ошибка загрузки настройки проверки обеда");
                LunchWeekdayTime = TimeSpan.FromHours(15);
                LunchWeekendTime = TimeSpan.FromHours(19);
                LunchWeekdayCheckIsOn = true;
                LunchWeekendCheckIsOn = true;
                UpdateLunchCheckBell();
            }
            finally
            {
                _isLoadingLunchCheck = false;
            }
        }

        private void UpdateLunchCheckBell()
        {
            var enabled = LunchWeekdayCheckIsOn || LunchWeekendCheckIsOn;
            LunchCheckBellGlyph = enabled ? "\uEA8F" : "\uE7ED";
            LunchCheckBellBrush = new SolidColorBrush(enabled ? Colors.Green : Colors.Gray);
        }

        private async Task SaveLunchCheckSettingAsync()
        {
            try
            {
                var isEnabled = LunchWeekdayCheckIsOn || LunchWeekendCheckIsOn;
                var notificationItem = new NotificationItem
                {
                    Id = LunchCheckSettingId,
                    ClientId = ClientId,
                    NotificationTaskId = $"{LunchTimesPrefix}{LunchWeekdayTime.Hours:00}:{LunchWeekdayTime.Minutes:00}:{LunchWeekdayTime.Seconds:00};{LunchWeekendTime.Hours:00}:{LunchWeekendTime.Minutes:00}:{LunchWeekendTime.Seconds:00};{LunchWeekdayCheckIsOn};{LunchWeekendCheckIsOn}",
                    IsEnabled = isEnabled.ToString(),
                    TimerId = Guid.NewGuid().ToString(),
                    NotificationTime = LunchWeekdayTime.ToString(),
                    MondayEnabled = false.ToString(),
                    TuesdayEnabled = false.ToString(),
                    WednesdayEnabled = false.ToString(),
                    ThursdayEnabled = false.ToString(),
                    FridayEnabled = false.ToString(),
                    SaturdayEnabled = false.ToString(),
                    SundayEnabled = false.ToString(),
                    CreatedAt = DateTime.UtcNow.ToString("O")
                };

                if (_lunchCheckSettingExists)
                {
                    await _grpcClient.NotificationsDeleteAsync(new NotificationItemId
                    {
                        Id = LunchCheckSettingId,
                        ClientId = ClientId
                    });
                    _lunchCheckSettingExists = false;
                }

                var response = await _grpcClient.NotificationsCreateAsync(notificationItem);
                if (response.Success)
                    _lunchCheckSettingExists = true;
                else
                    throw new InvalidOperationException(response.Message);

                _logger.LogAndNotify(
                    this,
                    isEnabled ? "Настройки проверки обеда сохранены" : "Проверка обеда отключена",
                    NotificationType.Info);
            }
            catch (Exception ex)
            {
                _logger.Error(ex, $"Ошибка сохранения настройки проверки обеда: {ex}");
                _logger.LogAndNotify(this, "Не удалось сохранить настройку проверки обеда", NotificationType.Error);
            }
        }

        private static (TimeSpan WeekdayTime, TimeSpan WeekendTime, bool WeekdayEnabled, bool WeekendEnabled) ResolveLunchCheckSettings(string? notificationTaskId)
        {
            var weekdayTime = TimeSpan.FromHours(15);
            var weekendTime = TimeSpan.FromHours(19);
            var weekdayEnabled = true;
            var weekendEnabled = true;

            if (!string.IsNullOrWhiteSpace(notificationTaskId) &&
                notificationTaskId.StartsWith(LunchTimesPrefix, StringComparison.Ordinal))
            {
                var parts = notificationTaskId.Split(';');
                if (parts.Length >= 3 &&
                    TimeSpan.TryParse(parts[1], out var weekday) &&
                    TimeSpan.TryParse(parts[2], out var weekend))
                {
                    weekdayTime = weekday;
                    weekendTime = weekend;
                }

                if (parts.Length >= 5)
                {
                    if (bool.TryParse(parts[3], out var parsedWeekdayEnabled))
                        weekdayEnabled = parsedWeekdayEnabled;
                    if (bool.TryParse(parts[4], out var parsedWeekendEnabled))
                        weekendEnabled = parsedWeekendEnabled;
                }
            }

            return (weekdayTime, weekendTime, weekdayEnabled, weekendEnabled);
        }

        public void ResetSettingsToDefolt()
        {
            NotificationIsOn = false;
            NotificationTime = TimeSpan.Zero;
            MondayIsChecked = true;
            TuesdayIsChecked = true;
            WednesdayIsChecked = true;
            ThursdayIsChecked = true;
            FridayIsChecked = true;
            SaturdayIsChecked = false;
            SundayIsChecked = false;

            SettingsChanged = false;
        }

        public NotificationsCollectionModel NotificationEntityToNotificationCollectionModel(NotificationEntity notificationEntity)
        {
            return new NotificationsCollectionModel(_grpcClient)
            {
                IsInitializing = true,
                ClientIdModel = notificationEntity.ClientId,
                NotificationIdModel = notificationEntity.Id,
                NotificationIsOnModel = notificationEntity.IsEnabled,
                IsEnabledModel = notificationEntity.IsEnabled,
                NotificationTimeModel = notificationEntity.NotificationTime,
                MondayIsCheckedModel = notificationEntity.MondayEnabled,
                TuesdayIsCheckedModel = notificationEntity.TuesdayEnabled,
                WednesdayIsCheckedModel = notificationEntity.WednesdayEnabled,
                ThursdayIsCheckedModel = notificationEntity.ThursdayEnabled,
                FridayIsCheckedModel = notificationEntity.FridayEnabled,
                SaturdayIsCheckedModel = notificationEntity.SaturdayEnabled,
                SundayIsCheckedModel = notificationEntity.SundayEnabled
            };
        }


        private NotificationService.NotificationServiceClient GetAppEnvironment()
        {
            var environment = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
                   ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
                   ?? "Production";

            _logger.Info($"Application environment: {environment}");

            switch (environment.ToLower())
            {
                case "development":
                    _serverUrl = _grpcChannelDebug;
                    LogingAppEnvironment(environment, string.Empty, _serverUrl);
                    break;
                case "production":
                    _serverUrl = _grpcChannelRelease;
                    LogingAppEnvironment(environment, string.Empty, _serverUrl);
                    break;
                default:
                    _serverUrl = _grpcChannelRelease;
                    LogingAppEnvironment(environment, "DEFAULT", _serverUrl);
                    break;
            }

            return _grpcClient;
        }

        private void LogingAppEnvironment(string environment, string environmentType, GrpcChannel grpcChannel)
        {
            _logger.Info($"gRPC client trying to start in {environmentType} [{environment.ToLower()}] environment with - [{grpcChannel.Target}] address");
            _grpcClient = new NotificationService.NotificationServiceClient(grpcChannel);
        }
    }
}
