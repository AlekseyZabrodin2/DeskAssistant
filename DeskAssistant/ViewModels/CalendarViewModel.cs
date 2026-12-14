using BirthdaysGrpcService;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskAssistant.Core.Extensions;
using DeskAssistant.Core.Models;
using DeskAssistant.Extensions;
using DeskAssistant.Helpers;
using DeskAssistant.Models;
using DeskAssistant.Views;
using DeskAssistant.WebClient;
using Grpc.Net.Client;
using GrpcService;
using Microsoft.UI;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NLog;
using NotificationGrpcClient;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace DeskAssistant.ViewModels
{
    public partial class CalendarViewModel : ObservableObject, INotifiable
    {
        private static readonly ILogger _logger = LogManager.GetCurrentClassLogger();
        private Frame _contentFrame;
        public event Action? TasksUpdated;
        private LoggerHelper _loggerHelper = new(); 
        private readonly NotificationItemExtensions _notificationExtensions = new();
        private TaskService.TaskServiceClient _grpcClient;
        private NotificationService.NotificationServiceClient _grpcNotificationClient;
        private BirthdayService.BirthdayServiceClient _birthdayGrpcClient;
        private EnumExtensions _enumExtensions = new();
        private BirthdayItemExtensions _birthdayExtensions = new();
        private GrpcChannel _serverUrl; 
        private bool _disposed = false;

        // gRPC сервер в debug запускается на порту 5000
        private readonly GrpcChannel _grpcChannelDebug = GrpcChannel.ForAddress("http://localhost:5000");
        // gRPC сервер в release запускается на порту 5218
        private readonly GrpcChannel _grpcChannelRelease = GrpcChannel.ForAddress("http://localhost:5218");

        public string LableForTodayTasks
        {
            get => $"Задачи - [ {SelectedDate} ] ({DayTasksCount})";
        }

        public string LableForWeekTasks
        {
            get => $"Задачи недели [ {DateTime.Now.Date.ToShortDateString()} - {WeekPeriod} ] ({WeekTasksCount})";
        }

        [NotifyPropertyChangedFor(nameof(LableForTodayTasks))]
        [ObservableProperty]
        public partial int DayTasksCount { get; set; }

        [NotifyPropertyChangedFor(nameof(LableForWeekTasks))]
        [ObservableProperty]
        public partial int WeekTasksCount { get; set; }

        [NotifyPropertyChangedFor(nameof(LableForTodayTasks))]
        [ObservableProperty]
        public partial DateOnly SelectedDate { get; set; }

        [ObservableProperty]
        public partial DateOnly WeekPeriod { get; set; }

        [ObservableProperty]
        public partial string NotificationMessageText { get; set; }

        [ObservableProperty]
        public partial string DiagnosticsMessage { get; set; }

        [ObservableProperty]
        public partial SolidColorBrush NotificationMessageBrush { get; set; }

        [ObservableProperty]
        public partial Brush DiagnosticMessageBrush { get; set; }

        [ObservableProperty]
        public partial Brush EchoServerButtonBrush { get; set; }

        [ObservableProperty]
        public partial string ServerButtonIcon { get; set; }

        [ObservableProperty]
        public partial Brush EchoDataBaseButtonBrush { get; set; }

        [ObservableProperty]
        public partial string DataBaseButtonIcon { get; set; }

        [ObservableProperty]
        public partial string NotificationsIcon { get; set; }

        [ObservableProperty]
        public partial Brush NotificationsIconBrush { get; set; }

        [ObservableProperty]
        public partial CalendarTaskModel CalendarTaskModel { get; set; }

        [ObservableProperty]
        public partial ObservableCollection<CalendarTaskModel> AllTasks { get; set; }

        [ObservableProperty]
        public partial ObservableCollection<CalendarTaskModel> MonthTasks { get; set; }

        [ObservableProperty]
        public partial ObservableCollection<CalendarTaskModel> SelectedDayTasks { get; set; }

        [ObservableProperty]
        public partial ObservableCollection<CalendarTaskModel> WeekTasks { get; set; }
                
        public AsyncRelayCommand? InitializeCommand { get; }

        private readonly SettingPageViewModel _settingPageViewModel;

        [ObservableProperty]
        public partial string NotificationsTooltipText { get; set; }

        public ObservableCollection<BirthdayPeopleModel> BirthdayPeoples { get; set; }

        public string _clientId = "DeskAssistant_Tasks";



        public CalendarViewModel()
        {
            _grpcClient = GetAppEnvironmentForTaskGrpc();
            _grpcNotificationClient = GetAppEnvironmentForNotificationGrpc();
            _birthdayGrpcClient = GetAppEnvironmentForBirthdayGrpc();

            _ = DeleteExpiredTasks(15);

            AllTasks = new();
            MonthTasks = new();
            WeekTasks = new();
            SelectedDayTasks = new();
            BirthdayPeoples = new();

            _settingPageViewModel = new();

            AllTasks.CollectionChanged += OnTasksCollectionChanged;

            InitializeCommand = new AsyncRelayCommand(InitializeAsync);

            _ = InitializeCommand.ExecuteAsync(null);
        }


        public void InitializeFrame(Frame contentFrame)
        {
            _contentFrame = contentFrame;
        }

        

        private void OnTasksCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            _loggerHelper.LogEnteringTheMethod();

            if (e.NewItems != null)
            {
                foreach (CalendarTaskModel item in e.NewItems)
                {
                    item.PropertyChanged += OnTaskPropertyChanged;
                }
            }

            if (e.OldItems != null)
            {
                foreach (CalendarTaskModel item in e.OldItems)
                {
                    item.PropertyChanged -= OnTaskPropertyChanged;
                }
            }
        }

        private async void OnTaskPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            _loggerHelper.LogEnteringTheMethod();

            try
            {
                if (e.PropertyName == nameof(CalendarTaskModel.IsCompleted))
                {
                    var task = sender as CalendarTaskModel;
                    if (task == null || !task.IsCompleted)
                        return;

                    task.CompletedDate = DateTime.UtcNow;
                    task.Status = _enumExtensions.StatusToString(TaskStatusEnum.Completed);
                    task.NotificationIsOn = !task.IsCompleted;

                    var request = CalendarTaskModelToGrpcTask(task);
                    await _grpcClient.UpdateTaskAsync(request);

                    var statusRequest = new NotificationItemStatus();
                    statusRequest = _notificationExtensions.CalendarItemToNotificationItemStatus(task);
                    await _grpcNotificationClient.NotificationsSetStatusAsync(statusRequest);

                    await GetAllTasksFromDbAsync();
                    await GetTasksForSelectedDateAsync();
                    OnPropertyChanged(nameof(WeekTasks));
                    OnPropertyChanged(nameof(LableForTodayTasks));
                    OnPropertyChanged(nameof(LableForWeekTasks));
                }
            }
            catch (Exception ex)
            {
                var message = $"[ Can`t update property - {ex.InnerException?.Message} ]";
                _logger.LogAndNotify(this, message, NotificationType.Error);
            }
        }

        private async Task InitializeAsync()
        {
            try
            {
                _loggerHelper.LogEnteringTheMethod();
                GetWeekPeriodAndSelectedDate();
                await GetBirthdaysFromDbAsync();
                await GetAllTasksFromDbAsync();
                await CheckForNotificationsAsync();
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Ошибка инициализации");
            }
        }

        [RelayCommand]
        private async Task CreateNewTask()
        {
            try
            {
                var requestNotification = new NotificationClientIdRequest();
                requestNotification.ClientId = _clientId;

                var notificationList = await _grpcNotificationClient.NotificationsGetSettingsAsync(requestNotification);
                if (!notificationList.Success)
                    return;

                var taskId = $"{notificationList.Notification.Count}-{"Tasks"}_{DateTime.Now:ddMMyyyyHHmmssfff}";
                var id = notificationList.Notification.Count.ToString();


                var dialogVm = new AddTaskDialogViewModel
                {
                    DialogDueDate = SelectedDate
                };

                var dialogControl = new AddTaskDialogControl(dialogVm);
                var dialog = new ContentDialog
                {
                    Title = "Добавить задачу",
                    PrimaryButtonText = "Сохранить",
                    CloseButtonText = "Отмена",
                    DefaultButton = ContentDialogButton.Primary,
                    Content = dialogControl,
                    XamlRoot = App.MainWindow.Content.XamlRoot
                };

                var result = await dialog.ShowAsync();

                if (result == ContentDialogResult.Primary)
                {
                    var vm = dialogControl.ViewModel;
                    var newTask = new CalendarTaskEntity
                    {
                        Id = taskId,
                        Name = vm.DialogName,
                        Description = vm.DialogDescription,
                        CreatedDate = DateTime.UtcNow,
                        DueDate = vm.DialogDueDate,
                        ReminderTime = vm.NotificationTime,
                        Priority = vm.DialogPriority == 0 ? PrioritiesLevelEnum.Низкий : vm.DialogPriority,
                        Category = vm.DialogCategory == null ? "Разное" : vm.DialogCategory,
                        IsCompleted = false,
                        Status = TaskStatusEnum.Pending,
                        Tags = vm.DialogTags == null ? "#общие" : vm.DialogTags,
                        RecurrencePattern = "None"
                    };

                    var today = DateOnly.FromDateTime(DateTime.Today);
                    if (newTask.DueDate < today && !newTask.IsCompleted)
                    {
                        newTask.Status = TaskStatusEnum.Expired;
                    }

                    if (string.IsNullOrEmpty(vm.DialogName) ||
                        string.IsNullOrEmpty(vm.DialogDescription))
                        return;

                    vm.DialogName = string.Empty;
                    vm.DialogDescription = string.Empty;
                    vm.DialogPriority = 0;
                    vm.DialogCategory = null;

                    var request = new TaskItem
                    {
                        Id = taskId,
                        Name = newTask.Name ?? "",
                        Description = newTask.Description ?? "",
                        CreatedDate = newTask.CreatedDate.ToString() ?? "",
                        DueDate = newTask.DueDate.ToString("dd.MM.yyyy") ?? "",
                        ReminderTime = newTask.ReminderTime.ToString() ?? "",
                        IsNotificationOn = vm.NotificationIsOn.ToString() ?? "",
                        Priority = _enumExtensions.PrioritiesLevelToString(newTask.Priority) ?? "",
                        Category = newTask.Category ?? "",
                        IsCompleted = newTask.IsCompleted.ToString() ?? "",
                        Status = _enumExtensions.StatusToString(newTask.Status) ?? "",
                        Tags = vm.DialogTags == null ? "#общие" : vm.DialogTags,
                        RecurrencePattern = "None"
                    };
                    
                    await _grpcClient.CreateTaskAsync(request);
                    await GetAllTasksFromDbAsync();

                    if (vm.NotificationIsOn)
                    {
                        await SaveNotificationsInDbAsync(request);
                    }

                    var message = "[ Task create successfully ]";
                    _logger.LogAndNotify(this, message, NotificationType.Info);
                }
                TasksUpdated?.Invoke();
            }
            catch (Exception ex)
            {
                var message = $"[ Can`t create task - {ex.InnerException?.Message} ]";
                _logger.LogAndNotify(this, message, NotificationType.Error);
            }            
        }

        [RelayCommand]
        private async Task OpenWebClientAndOrderLunch()
        {
            var cafeSettings = App.GetService<Microsoft.Extensions.Options.IOptions<CafeLunchSettings>>().Value;
            var customer = new WebBrowser(_logger, _grpcClient, cafeSettings);
            await customer.OrderLunchAsync();

            await GetAllTasksFromDbAsync();
        }

        [RelayCommand]
        private async Task OpenMonthTasks()
        {
            await GetAllTasksFromDbAsync();

            MonthTasks.Clear();

            MonthTasks = new ObservableCollection<CalendarTaskModel>(
                AllTasks.Where(task => task.DueDate.Month == DateTime.Now.Month
                && task.DueDate.Year == DateTime.Now.Year));

            _logger.Info($"All tasks count - [{AllTasks.Count}], Month tasks count - [{MonthTasks.Count}] ");

            _contentFrame.Content = new MonthTasksUserControl(this);
        }

        [RelayCommand]
        private void BackToCalendarView()
        {
            _contentFrame.Content = new CalendarUserControl(this);
        }

        [RelayCommand]
        private async Task GetEchoGrpcServer()
        {
            await EchoServerAsync();
        }

        [RelayCommand]
        private async Task GetEchoPgDataBase()
        {
            await EchoDataBaseAsync();
        }

        private TaskService.TaskServiceClient GetAppEnvironmentForTaskGrpc()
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

            _ = EchoDataBaseAsync();
            _ = EchoServerAsync();

            return _grpcClient;
        }

        private NotificationService.NotificationServiceClient GetAppEnvironmentForNotificationGrpc()
        {
            var environment = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
                   ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
                   ?? "Production";

            _logger.Info($"Application environment: {environment}");

            switch (environment.ToLower())
            {
                case "development":
                    _serverUrl = _grpcChannelDebug;
                    LogingAppEnvironmentForNotificationGrpc(environment, string.Empty, _serverUrl);
                    break;
                case "production":
                    _serverUrl = _grpcChannelRelease;
                    LogingAppEnvironmentForNotificationGrpc(environment, string.Empty, _serverUrl);
                    break;
                default:
                    _serverUrl = _grpcChannelRelease;
                    LogingAppEnvironmentForNotificationGrpc(environment, "DEFAULT", _serverUrl);
                    break;
            }

            return _grpcNotificationClient;
        }

        private BirthdayService.BirthdayServiceClient GetAppEnvironmentForBirthdayGrpc()
        {
            var environment = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
                   ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
                   ?? "Production";

            _logger.Info($"Application environment: {environment}");

            switch (environment.ToLower())
            {
                case "development":
                    _serverUrl = _grpcChannelDebug;
                    LogingAppEnvironmentForBirthdayGrpc(environment, string.Empty, _serverUrl);
                    break;
                case "production":
                    _serverUrl = _grpcChannelRelease;
                    LogingAppEnvironmentForBirthdayGrpc(environment, string.Empty, _serverUrl);
                    break;
                default:
                    _serverUrl = _grpcChannelRelease;
                    LogingAppEnvironmentForBirthdayGrpc(environment, "DEFAULT", _serverUrl);
                    break;
            }

            return _birthdayGrpcClient;
        }

        private async Task GetAllTasksFromDbAsync()
        {
            _loggerHelper.LogEnteringTheMethod();

            try
            {
                bool getTasks = await GetTasksFromDbAsync();
                if (!getTasks) 
                    return;

                GetTasksForWeekPeriod();
                await GetTasksForSelectedDateAsync();

                var message = "[ Get all tasks successfully ]"; 
                _logger.LogAndNotify(this, message, NotificationType.Info);
            }
            catch (Exception ex)
            {
                var message = $"[ Can`t get all tasks from DB - {ex.InnerException?.Message} ]";
                _logger.LogAndNotify(this, message, NotificationType.Error);
            }            
        }

        private async Task<bool> GetBirthdaysFromDbAsync()
        {
            _loggerHelper.LogEnteringTheMethod();

            if (BirthdayPeoples == null)
                return false;

            try
            {
                BirthdayPeoples.Clear();
                _logger.Info($"Коллекция всех Дней Рождений очищена");

                var emptyRequest = new BirthdayEmptyRequest();
                var entities = await _birthdayGrpcClient.GetBirthdaysAsync(emptyRequest);
                if (!entities.Success)
                {
                    _logger.LogAndNotify(this, entities.Message, NotificationType.Error);
                    return false;
                }

                var existingIds = new HashSet<int>();

                foreach (var entity in entities.Birthdays)
                {
                    var birthdayPeopleModel = _birthdayExtensions.GrpcBirthdayItemToBirthdaysEntity(entity);

                    if (!existingIds.Contains(birthdayPeopleModel.Id))
                    {
                        if (BirthdayPeoples.Any(birthday => birthday.Id == birthdayPeopleModel.Id))
                        {
                            _logger.Warn($"❌ ДУБЛИКАТ: Попытка добавить дубликат ДР с номером [{birthdayPeopleModel.Id}] в BirthdayPeoples");
                            continue;
                        }

                        BirthdayPeoples.Add(new BirthdayPeopleModel
                        {
                            Id = birthdayPeopleModel.Id,
                            LastName = birthdayPeopleModel.LastName,
                            Name = birthdayPeopleModel.Name,
                            MiddleName = birthdayPeopleModel.MiddleName,
                            Birthday = (DateTime)birthdayPeopleModel.Birthday,
                            Email = birthdayPeopleModel.Email,

                        });
                        existingIds.Add(birthdayPeopleModel.Id);

                        _logger.Info($"ДР с номером [{birthdayPeopleModel.Id}] добавлен");
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                _logger.Error($"[ Can`t get all Birthdays from DB - {ex.InnerException?.Message} ]");
                return false;
            }
        }

        private async Task<bool> GetTasksFromDbAsync()
        {
            if (AllTasks == null)
                return false;

            try
            {
                AllTasks.Clear();
                _logger.Info($"Коллекция всех задач очищена");

                var emptyRequest = new EmptyRequest();
                var entities = await _grpcClient.GetAllTasksAsync(emptyRequest);
                if (!entities.Success)
                {
                    var message = $"[ {entities?.Message} ]";
                    _logger.LogAndNotify(this, message, NotificationType.Error);
                    return false;
                }

                var existingIds = new HashSet<string>();

                foreach (var entity in entities.Tasks)
                {
                    var taskModel = TaskModelToCalendarTask(entity);

                    if (!existingIds.Contains(taskModel.Id))
                    {
                        if (AllTasks.Any(dayTask => dayTask.Id == taskModel.Id))
                        {
                            _logger.Warn($"❌ ДУБЛИКАТ: Попытка добавить дубликат задачи с номером [{taskModel.Id}] в AllTasks");
                            continue;
                        }

                        AllTasks.Add(taskModel);
                        existingIds.Add(taskModel.Id);

                        _logger.Info($"Задача с номером [{taskModel.Id}] добавлена");
                    }
                }

                await RefreshExpiredTasksAsync();

                return true;
            }
            catch (Exception ex)
            {
                var message = $"[ Can`t get all tasks from DB - {ex.InnerException?.Message} ]";
                _logger.LogAndNotify(this, message, NotificationType.Error);

                return false;
            }            
        }

        private void GetWeekPeriodAndSelectedDate()
        {
            _loggerHelper.LogEnteringTheMethod();

            SelectedDate = DateOnly.FromDateTime(DateTime.Today);

            int daysUntilSunday = ((int)DayOfWeek.Sunday - (int)DateTime.Today.DayOfWeek + 7) % 7;
            WeekPeriod = DateOnly.FromDateTime(DateTime.Today).AddDays(daysUntilSunday);
        }

        public async Task GetTasksForSelectedDateAsync()
        {
            _loggerHelper.LogEnteringTheMethod();

            if (AllTasks == null || SelectedDayTasks == null || BirthdayPeoples == null)
                return;

            SelectedDayTasks.Clear();
            _logger.Info($"Коллекция задач на сегодня очищена");

            var today = DateOnly.FromDateTime(DateTime.Today);
            var selectedDate = SelectedDate;

            var taskForDate = AllTasks
                .Where(task => task.DueDate == selectedDate && !task.IsCompleted)
                .ToList();

            foreach (var task in taskForDate)
            {
                if (selectedDate == today)
                {
                    task.Status = _enumExtensions.StatusToString(TaskStatusEnum.InProgress);
                    var request = CalendarTaskModelToGrpcTask(task);
                    await _grpcClient.UpdateTaskAsync(request);
                }

                //SelectedDayTasks.Add(task);
                //_logger.Info($"Задача с номером [{task.Id}] добавлена на сегодня");

                if (SelectedDayTasks.Any(dayTask => dayTask.Id == task.Id))
                {
                    _logger.Warn($"❌ ДУБЛИКАТ: Задача с номером [{task.Id}] уже добавлена в SelectedDayTasks");
                    continue;
                }

                SelectedDayTasks.Add(task);
                _logger.Info($"Задача с номером [{task.Id}] добавлена в SelectedDayTasks");
            }

            var birthdaysForDate = BirthdayPeoples
                .Where(bday => DateOnly.FromDateTime(bday.Birthday) == selectedDate)
                .ToList();

            foreach (var birthday in birthdaysForDate)
            {
                if (SelectedDayTasks.Any(task => task.Id == birthday.Id.ToString()))
                {
                    _logger.Warn($"❌ ДУБЛИКАТ: ДР с номером [{birthday.Id}] уже добавлен в SelectedDayTasks");
                    continue;
                }

                SelectedDayTasks.Add(new CalendarTaskModel
                {
                    Category = "ДР",
                    Priority = PrioritiesLevelEnum.Средний,
                    Id = birthday.Id.ToString(),
                    Name = "ДР",
                    Description = $"День рождения празднует - [{birthday.LastName} {birthday.Name}]"
                });
                _logger.Info($"ДР с номером [{birthday.Id}] добавлен в SelectedDayTasks");
            }


            DayTasksCount = SelectedDayTasks.Count;

            TasksUpdated?.Invoke();
        }

        public void GetTasksForWeekPeriod()
        {
            _loggerHelper.LogEnteringTheMethod();

            if (AllTasks == null || WeekTasks == null)
                return;

            WeekTasks.Clear();

            var orderTasks = AllTasks
                .OrderByDescending(task => task.Priority)
                .ToList();

            foreach (var task in orderTasks)
            {
                var dueDate = task.DueDate;
                var today = DateOnly.FromDateTime(DateTime.Today);

                if (dueDate == today && !task.IsCompleted)
                {
                    task.Status = _enumExtensions.StatusToString(TaskStatusEnum.InProgress);
                }
                if (dueDate >= today && !task.IsCompleted)
                {
                    task.Status = _enumExtensions.StatusToString(TaskStatusEnum.Pending);
                }
                if (dueDate >= today && dueDate <= WeekPeriod)
                {
                    if (WeekTasks.Where(taskItem => taskItem.Id == task.Id).Any())
                    {
                        _logger.Info($"❌ ДУБЛИКАТ: Задача с номером [{task.Id}] уже добывлена в WeekTasks");
                        continue;
                    }

                    WeekTasks.Add(task);

                    _logger.Info($"Задача с номером [{task.Id}] успешно дабавлена в WeekTasks");
                }
            }
            WeekTasksCount = WeekTasks.Count;
        }

        private async Task RefreshExpiredTasksAsync()
        {
            try
            {
                var tasks = AllTasks.ToList();

                foreach (var task in tasks)
                {
                    var dueDate = task.DueDate;
                    var today = DateOnly.FromDateTime(DateTime.Today);

                    if (dueDate < today && !task.IsCompleted)
                    {
                        task.Status = _enumExtensions.StatusToString(TaskStatusEnum.Expired);

                        var request = CalendarTaskModelToGrpcTask(task);
                        await _grpcClient.UpdateTaskAsync(request);
                    }
                }
            }
            catch (Exception ex)
            {
                var message = $"[ Error checking expired tasks - {ex.InnerException?.Message} ]";
                _logger.LogAndNotify(this, message, NotificationType.Error);
            }            
        }

        public async Task OpenTaskDetailsAsync(CalendarTaskModel task)
        {
            var dialogVm = new AddTaskDialogViewModel
            {
                IsDoubleTapped = true,
                IsComboBoxDropdown = false,
                DialogName = task.Name,
                DialogDescription = task.Description,
                DialogDueDate = task.DueDate,
                DialogPriority = task.Priority,
                DialogCategory = task.Category                
            };

            var dialogControl = new AddTaskDialogControl(dialogVm);
            var dialog = new ContentDialog
            {
                Title = "Добавить задачу",
                CloseButtonText = "Закрыть",
                DefaultButton = ContentDialogButton.Primary,
                Content = dialogControl,
                XamlRoot = App.MainWindow.Content.XamlRoot
            };

            var result = await dialog.ShowAsync();
        }
                
        private TaskItem CalendarTaskModelToGrpcTask(CalendarTaskModel model)
        {
            return new TaskItem
            {
                Id = model.Id.ToString(),
                Name = model.Name,
                Description = model.Description,
                DueDate = model.DueDate.ToString("dd.MM.yyyy"),
                IsCompleted = model.IsCompleted.ToString(),
                Priority = _enumExtensions.PrioritiesLevelToString(model.Priority),
                IsNotificationOn = model.NotificationIsOn.ToString(),
                Category = model.Category,
                Status = model.Status,
                Tags = model.Tags,
                CreatedDate = model.CreatedDate.ToString(),
                DueTime = model.DueTime.ToString(),
                ReminderTime = model.ReminderTime.ToString(),
                CompletedDate = model.CompletedDate.ToString(),
                IsRecurring = model.IsRecurring.ToString(),
                RecurrencePattern = "None",
                Duration = model.Duration.ToString()
            };
        }

        private CalendarTaskModel TaskModelToCalendarTask(TaskItem entity)
        {
            if (entity == null)
            {
                _logger.Warn("TaskItem entity is null");
                return CreateDefaultCalendarTaskModel();
            }

            return new CalendarTaskModel
            {
                Id = string.IsNullOrEmpty(entity.Id) ? string.Empty : entity.Id,
                Name = entity.Name,
                Description = entity.Description,
                DueDate = string.IsNullOrEmpty(entity.DueDate) ? DateOnly.FromDateTime(DateTime.Now) : DateOnly.Parse(entity.DueDate),
                IsCompleted = entity.IsCompleted == null ? false : bool.Parse(entity.IsCompleted),
                NotificationIsOn = entity.IsNotificationOn == null ? false : bool.Parse(entity.IsNotificationOn),
                Priority = _enumExtensions.PrioritiesLevelFromString(entity.Priority),
                Category = entity.Category,
                Status = entity.Status,
                Tags = entity.Tags,
                CreatedDate = entity.CreatedDate == "" ? null : DateTime.SpecifyKind(DateTime.Parse(entity.CreatedDate), DateTimeKind.Utc),
                DueTime = entity.DueTime == "" ? null : TimeSpan.Parse(entity.DueTime),
                ReminderTime = TimeSpan.Parse(entity.ReminderTime),
                CompletedDate = entity.CompletedDate == "" ? null : DateTime.SpecifyKind(DateTime.Parse(entity.CompletedDate), DateTimeKind.Utc),
                IsRecurring = string.IsNullOrEmpty(entity.IsRecurring) ? false : bool.Parse(entity.IsRecurring),
                RecurrencePattern = entity.RecurrencePattern,
                Duration = entity.Duration == "" ? null : TimeSpan.Parse(entity.Duration)
            };
        }

        private CalendarTaskModel CreateDefaultCalendarTaskModel()
        {
            return new CalendarTaskModel
            {
                Id = "New Id Task",
                Name = "Default Task",
                Description = "Default description",
                DueDate = DateOnly.FromDateTime(DateTime.Today),
                IsCompleted = false,
                Priority = PrioritiesLevelEnum.Низкий,
                Category = "Default",
                Status = "Pending",
                Tags = "#default",
                CreatedDate = DateTime.SpecifyKind(DateTime.Now, DateTimeKind.Utc)
            };
        }


        private async Task<bool> DeleteTaskById(string id)
        {
            try
            {
                var deleteRequest = new DeleteTaskRequest()
                {
                    TaskId = id
                };

                var response = await _grpcClient.DeleteTaskByIdAsync(deleteRequest);

                if (!response.Success)
                {
                    _logger.Error(response.Message);
                    return false;
                }

                _logger.Info(response.Message);
                return true;
            }
            catch (Exception ex)
            {
                SetErrorServerState(ex);
                return false;
            }
        }

        private async Task<bool> DeleteExpiredTasks(int daysToKeep)
        {
            try
            {
                var deleteRequest = new DeleteExpiredRequest()
                {
                    DaysToKeep = daysToKeep
                };

                var response = await _grpcClient.DeleteExpiredTasksAsync(deleteRequest);

                if (!response.Success)
                {
                    _logger.Error(response.Message);
                    return false;
                }

                _logger.Info(response.Message);
                return true;
            }
            catch (Exception ex)
            {
                _logger.Error(ex);
                return false;
            }
        }

        private async Task<bool> EchoServerAsync()
        {
            try
            {
                EchoServerButtonBrush = new SolidColorBrush(Colors.Gray);
                ServerButtonIcon = "\uEB63";
                var emptyRequest = new EmptyRequest();
                var response = await _grpcClient.ServerEchoAsync(emptyRequest);

                SetSuccessServerState(response.Message);

                _ = InitializeAsync();

                return true;
            }
            catch (Exception ex)
            {
                SetErrorServerState(ex);
                return false;
            }
        }

        private async Task<bool> EchoDataBaseAsync()
        {
            try
            {
                EchoDataBaseButtonBrush = new SolidColorBrush(Colors.Gray);
                DataBaseButtonIcon = "\uEB56";
                var emptyRequest = new EmptyRequest();
                var response = await _grpcClient.DataBaseEchoAsync(emptyRequest);
                if (!response.Success)
                {
                    SetErrorDatabaseState(response.Message);
                    return false;
                }

                SetSuccessDatabaseState(response.Message);

                _ = InitializeAsync();

                return true;
            }
            catch (Exception ex)
            {
                SetErrorDatabaseState("Database connection failed", ex);
                return false;
            }
        }

        private void SetSuccessServerState(string message)
        {
            DiagnosticsMessage = $"{_serverUrl.Target} - {message}";
            EchoServerButtonBrush = new SolidColorBrush(Colors.Green);
            ServerButtonIcon = "\uE701";
            DiagnosticMessageBrush = new SolidColorBrush(Colors.Green);
        }

        private void SetErrorServerState(Exception ex)
        {
            EchoServerButtonBrush = new SolidColorBrush(Colors.Red);
            ServerButtonIcon = "\uEB5E";
            DiagnosticMessageBrush = new SolidColorBrush(Colors.Red);
            DiagnosticsMessage = "gRPC Server is not available";
            _logger.Error(ex, DiagnosticsMessage);
        }

        private void SetSuccessDatabaseState(string message)
        {
            DiagnosticsMessage = $"{message}";
            EchoDataBaseButtonBrush = new SolidColorBrush(Colors.Green);
            DataBaseButtonIcon = "\uE839";
            DiagnosticMessageBrush = new SolidColorBrush(Colors.Green);
        }

        private void SetErrorDatabaseState(string message, Exception ex = null)
        {
            EchoDataBaseButtonBrush = new SolidColorBrush(Colors.Red);
            DataBaseButtonIcon = "\uEB55";
            DiagnosticMessageBrush = new SolidColorBrush(Colors.Red);
            DiagnosticsMessage = message;

            _logger.Error(DiagnosticsMessage);

            if (ex != null)
                _logger.Error(ex, message);
            else
                _logger.Error(message);
        }

        private void LogingAppEnvironment(string environment, string environmentType, GrpcChannel grpcChannel)
        {
            _logger.Info($"gRPC client trying to start in {environmentType} [{environment.ToLower()}] environment with - [{grpcChannel.Target}] address");
            _grpcClient = new TaskService.TaskServiceClient(grpcChannel);
            DiagnosticsMessage = $"gRPC trying start with - [{grpcChannel.Target}] address";
            DiagnosticMessageBrush = new SolidColorBrush(Colors.Gray);
        }

        private void LogingAppEnvironmentForBirthdayGrpc(string environment, string environmentType, GrpcChannel grpcChannel)
        {
            _logger.Info($"gRPC client trying to start in {environmentType} [{environment.ToLower()}] environment with - [{grpcChannel.Target}] address");
            _birthdayGrpcClient = new BirthdayService.BirthdayServiceClient(grpcChannel);
        }

        private void LogingAppEnvironmentForNotificationGrpc(string environment, string environmentType, GrpcChannel grpcChannel)
        {
            _logger.Info($"gRPC client trying to start in {environmentType} [{environment.ToLower()}] environment with - [{grpcChannel.Target}] address");
            _grpcNotificationClient = new NotificationService.NotificationServiceClient(grpcChannel);
        }

        private async Task CheckForNotificationsAsync()
        {
            await _settingPageViewModel.GetSettingsFromServerAsync();
            var activateNotifications = _settingPageViewModel.NotificationCollectionModel
                .Any(notification => notification.NotificationIsOnModel);

            if (!activateNotifications)
            {
                NotificationsIcon = "\uE7ED";
                NotificationsIconBrush = new SolidColorBrush(Colors.Gray);
                return;
            }

            NotificationsTooltipText = string.Empty;
            var notificationsTime = _settingPageViewModel.NotificationCollectionModel.Select(notif => notif.NotificationTimeModel);
            NotificationsTooltipText = string.Join("\n", notificationsTime);

            NotificationsIcon = "\uEA8F";
            NotificationsIconBrush = new SolidColorBrush(Colors.Green);
        }

        private async Task SaveNotificationsInDbAsync(TaskItem task)
        {
            try
            {                
                var timerId = Guid.NewGuid();

                var settings = _notificationExtensions.CalendarItemToNotificationEntity(_clientId, task, timerId);
                var notificationItem = _notificationExtensions.NotificationEntityToNotificationItem(settings);

                var response = await _grpcNotificationClient.NotificationsCreateAsync(notificationItem);

                if (response.Success)
                {
                    _logger.LogAndNotify(this, $"✅ Уведомление {settings.Id} успешно сохранено", NotificationType.Success);
                }
            }
            catch (Exception ex)
            {
                var message = $"{(string.IsNullOrEmpty(ex.InnerException.Message) ? "Ошибка при сохранении уведомления в БД" : ex.InnerException.Message)}";
                _logger.LogAndNotify(this, message, NotificationType.Error);
            }
        }
    }
}
