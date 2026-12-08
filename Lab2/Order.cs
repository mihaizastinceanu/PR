namespace Lab2;

public sealed class Product
{
    public string Name { get; }
    public int Seconds { get; }     // preparation time of one piece
    public int Stock { get; set; }  // changed only under Shop's lock

    public Product(string name, int seconds) { Name = name; Seconds = seconds; }
}

public enum OrderState { Waiting, Preparing, Ready, Cancelled }

public sealed class Order
{
    public int Number { get; }
    public Session Owner { get; }
    public Dictionary<Product, int> Items { get; }
    public int Seconds { get; }
    public OrderState State { get; set; } = OrderState.Waiting;   // changed only under Shop's lock

    // Set when the client disappears: wakes the worker that is preparing this order.
    public ManualResetEventSlim CancelSignal { get; } = new(false);

    public Order(int number, Session owner, Dictionary<Product, int> items)
    {
        Number = number;
        Owner = owner;
        Items = items;
        Seconds = items.Sum(i => i.Key.Seconds * i.Value);
    }

    public override string ToString() =>
        string.Join(" ", Items.Select(i => $"{i.Key.Name} {i.Value}"));
}
