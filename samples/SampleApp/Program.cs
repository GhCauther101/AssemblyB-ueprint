using System.Runtime.InteropServices;

namespace SampleApp;

public enum OrderState : byte { New, Paid, Shipped }

[StructLayout(LayoutKind.Sequential)]
public struct Money
{
    public byte Currency;
    public long Cents;
    public short Flags;
}

public interface INotifier
{
    void Notify(string message);
}

public class ConsoleNotifier : INotifier
{
    public void Notify(string message) => Console.WriteLine(message);
}

public class Entity
{
    public int Id;
}

public class Order : Entity
{
    public static int Count;
    public bool Urgent;
    public string Customer = "";
    public Money Total;
    public OrderState State { get; set; }
}

public class OrderService(INotifier notifier)
{
    public void Place(string customer, int quantity)
    {
        var order = new Order { Customer = customer };
        var price = quantity * 250;
        Pay(order, price);
    }

    private void Pay(Order order, int cents)
    {
        order.Total.Cents = cents;
        order.State = OrderState.Paid;
        notifier.Notify("paid");
    }

    public async Task<int> ShipAsync(int id)
    {
        await Task.Delay(1);
        notifier.Notify("shipped");
        return id;
    }
}

public static class Program
{
    public static async Task Main()
    {
        var service = new OrderService(new ConsoleNotifier());
        service.Place("Ada", 3);
        await service.ShipAsync(7);
    }
}
