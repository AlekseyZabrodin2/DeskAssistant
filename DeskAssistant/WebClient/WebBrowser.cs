using DeskAssistant.Core.Extensions;
using GrpcService;
using Microsoft.Playwright;
using NLog;
using System.Text.RegularExpressions;

namespace DeskAssistant.WebClient
{
    public class WebBrowser
    {
        private static readonly TimeSpan OrderWaitTimeout = TimeSpan.FromMinutes(15);
        private static readonly TimeSpan CartPollInterval = TimeSpan.FromSeconds(1);
        private const string OrdersPageMarker = "/user?orders";

        private readonly ILogger _logger;
        private readonly TaskService.TaskServiceClient _grpcClient;
        private readonly CafeLunchSettings _settings;
        private readonly EnumExtensions _enumExtensions = new();
        private readonly BrowserLocators _locators = new();
        private List<OrderItem> _lastCartSnapshot = new();



        public WebBrowser(ILogger logger, TaskService.TaskServiceClient grpcClient, CafeLunchSettings settings)
        {
            _logger = logger;
            _grpcClient = grpcClient;
            _settings = settings;
        }



        public async Task OrderLunchAsync()
        {
            try
            {
                using var playwright = await Playwright.CreateAsync();

                if (!Path.Exists(playwright.Chromium.ExecutablePath))
                {
                    Microsoft.Playwright.Program.Main(new[] { "install" });
                }

                // await using закроет браузер даже при ошибке
                await using var browser = await playwright.Chromium.LaunchAsync(
                    new()
                    {
                        Headless = false
                    });

                var page = await browser.NewPageAsync();

                await SetupPageAsync(page);
                await LoginAsync(page);
                await NavigateToWeekMenuAsync(page);

                // Заказ пользователь оформляет вручную: ждём переход на страницу заказов и создаём задачи
                await WaitForOrderAndCreateTasksAsync(page);
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Ошибка при работе с сайтом кафе");
            }
        }

        private async Task SetupPageAsync(IPage page)
        {
            await page.SetViewportSizeAsync(1900, 925);
            await page.GotoAsync(_locators.CafeBalukUrl);

            _logger.Info("Browser is Open");
        }

        private async Task LoginAsync(IPage page)
        {
            if (string.IsNullOrWhiteSpace(_settings.Login) || string.IsNullOrWhiteSpace(_settings.Password))
            {
                throw new InvalidOperationException("Не заданы логин или пароль кафе в настройке CafeLunch (appsettings).");
            }

            await page.ClickAsync(_locators.AuthorisationButton);
            _logger.Trace("Authorisation button is clicked");

            await page.FillAsync(_locators.PhoneSelectorField, _settings.Login);
            _logger.Trace("Phone field is filled");

            await page.FillAsync(_locators.PasswordSelectorField, _settings.Password);
            _logger.Trace("Password field is filled");

            await page.ClickAsync(_locators.LoginButton);
            _logger.Trace("Login button is clicked");

            await page.WaitForLoadStateAsync(LoadState.NetworkIdle);

            _logger.Info("User is authorized");
        }

        private async Task NavigateToWeekMenuAsync(IPage page)
        {
            try
            {
                _logger.Trace("Перехожу на страницу недельного меню...");

                await page.GotoAsync(_locators.WeekMenuUrl);

                await page.WaitForLoadStateAsync(LoadState.NetworkIdle);

                if (!page.Url.Contains("week"))
                {
                    _logger.Error("Не перешли на страницу недельного меню");
                }

                _logger.Info("Navigate to week menu success");
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Ошибка перехода на страницу меню");
            }
        }

        private async Task WaitForOrderAndCreateTasksAsync(IPage page)
        {
            _lastCartSnapshot = new List<OrderItem>();
            var deadline = DateTime.UtcNow + OrderWaitTimeout;
            string lastSnapshotSignature = string.Empty;

            _logger.Info("Жду оформления заказа на сайте...");

            while (!page.IsClosed && DateTime.UtcNow < deadline)
            {
                if (page.Url.Contains(OrdersPageMarker, StringComparison.OrdinalIgnoreCase))
                    break;

                var items = await TryParseCartAsync(page);
                if (items.Count > 0)
                {
                    var signature = BuildSignature(items);
                    if (signature != lastSnapshotSignature)
                    {
                        lastSnapshotSignature = signature;
                        _lastCartSnapshot = items;
                        LogCart(items);
                    }
                }

                await Task.Delay(CartPollInterval);
            }

            if (page.IsClosed)
            {
                _logger.Warn("Браузер закрыт до оформления заказа, задача не создана");
                return;
            }

            if (!page.Url.Contains(OrdersPageMarker, StringComparison.OrdinalIgnoreCase))
            {
                _logger.Warn("Страница заказов не открылась за отведённое время, задача не создана");
                return;
            }

            if (_lastCartSnapshot.Count == 0)
            {
                _logger.Warn("Заказ оформлен, но состав корзины не был прочитан, задача не создана");
                return;
            }

            foreach (var dateGroup in _lastCartSnapshot.GroupBy(item => item.Date))
            {
                await CreateTaskForLunch(dateGroup.ToList(), dateGroup.Key);
            }

            _lastCartSnapshot = new List<OrderItem>();
            _logger.Info("Задачи на обед созданы");
        }

        private async Task<List<OrderItem>> TryParseCartAsync(IPage page)
        {
            try
            {
                return await ParseOrdersTableAsync(page);
            }
            catch (PlaywrightException ex)
            {
                // Страница в этот момент может перезагружаться
                _logger.Trace($"Корзина пока не читается: {ex.Message}");
                return new List<OrderItem>();
            }
        }

        private async Task<List<OrderItem>> ParseOrdersTableAsync(IPage page)
        {
            var orderItems = new List<OrderItem>();

            var dateOrder = await page.QuerySelectorAllAsync(_locators.DateHeader);

            foreach (var dayHeader in dateOrder)
            {
                var dateText = await dayHeader.TextContentAsync();

                var dateMatch = Regex.Match(dateText ?? string.Empty, @"\d{2}\.\d{2}\.\d{4}");

                if (!dateMatch.Success) continue;

                var orderDate = dateMatch.Value;

                var nextSibling = await dayHeader.EvaluateHandleAsync(_locators.ElementSibling);
                if (nextSibling == null) continue;

                var table = await nextSibling.AsElement().QuerySelectorAsync(_locators.OrderTable);
                if (table == null) continue;

                var productCells = await table.QuerySelectorAllAsync("td.cart-product-name");
                foreach (var cell in productCells)
                {
                    var productLink = await cell.QuerySelectorAsync(_locators.ProductLink);
                    var productName = (productLink == null ? null : await productLink.TextContentAsync())?.Trim();
                    if (string.IsNullOrEmpty(productName))
                        continue;

                    var dishesElement = await cell.QuerySelectorAsync("em");
                    var dishesText = (dishesElement == null ? null : await dishesElement.TextContentAsync())?.Trim();
                    var dishes = string.IsNullOrWhiteSpace(dishesText)
                        ? new List<string>()
                        : dishesText
                            .Split(',', StringSplitOptions.RemoveEmptyEntries)
                            .Select(dish => dish.Trim())
                            .Where(dish => !string.IsNullOrEmpty(dish))
                            .ToList();

                    orderItems.Add(new OrderItem
                    {
                        Date = orderDate,
                        ProductName = productName,
                        Dishes = dishes
                    });
                }
            }

            return orderItems;
        }

        private static string BuildSignature(IEnumerable<OrderItem> items)
        {
            return string.Join("|", items.Select(item =>
                $"{item.Date}:{item.ProductName}:{string.Join(",", item.Dishes)}"));
        }

        private void LogCart(IEnumerable<OrderItem> items)
        {
            foreach (var group in items.GroupBy(item => item.Date))
            {
                _logger.Info($"Корзина на {group.Key}: {string.Join("; ", group.Select(item => item.ProductName))}");
            }
        }

        private async Task CreateTaskForLunch(IReadOnlyList<OrderItem> orderItems, string dueDate)
        {
            var emptyRequest = new EmptyRequest();
            var taskList = await _grpcClient.GetAllTasksAsync(emptyRequest);
            var taskId = $"{taskList.Tasks.Count}-{"Tasks"}_{DateTime.Now:ddMMyyyyHHmmssfff}";

            // Формат как в Telegram-боте: "Комплекс N" первой строкой (для отметок ✅), затем блюда с "•"
            var complexNumber = orderItems
                .Select(item => Regex.Match(item.ProductName, @"Комплекс\s*(\d+)", RegexOptions.IgnoreCase))
                .FirstOrDefault(match => match.Success)?.Groups[1].Value;

            var lines = new List<string>();
            if (!string.IsNullOrEmpty(complexNumber))
                lines.Add($"Комплекс {complexNumber}");

            var dishes = orderItems.SelectMany(item => item.Dishes).ToList();
            if (dishes.Count > 0)
            {
                lines.AddRange(dishes.Select(dish => $"• {dish}"));
            }
            else
            {
                var fallbackItems = orderItems
                    .Select(item => item.ProductName)
                    .Where(name => !Regex.IsMatch(name, @"^\s*Комплекс\s*\d+\s*$", RegexOptions.IgnoreCase))
                    .ToList();
                lines.AddRange(fallbackItems.Select(item => $"• {item}"));
            }

            var request = new TaskItem
            {
                Id = taskId,
                Name = "Заказ обеда",
                Description = string.Join("\n", lines),
                CreatedDate = DateTime.Now.ToString(),
                DueDate = dueDate,
                ReminderTime = TimeSpan.Zero.ToString(),
                IsNotificationOn = false.ToString(),
                Priority = _enumExtensions.PrioritiesLevelToString(PrioritiesLevelEnum.Средний),
                Category = "Обеды",
                IsCompleted = false.ToString(),
                Status = _enumExtensions.StatusToString(TaskStatusEnum.Pending),
                Tags = "#общие",
                RecurrencePattern = "None"
            };

            await _grpcClient.CreateTaskAsync(request);
        }
    }
}
