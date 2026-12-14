namespace DeskAssistant.WebClient
{
    public class OrderItem
    {
        public string Date { get; set; }
        public string ProductName { get; set; }
        public List<string> Dishes { get; set; } = new();
    }
}
