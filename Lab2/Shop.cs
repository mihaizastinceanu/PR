using System.Collections.Concurrent;
using System.Globalization;

namespace Lab2;

// The shared part of the server: stock, orders, the order queue, the workers and the provider.
// Every read-check-write of the stock happens under ONE lock (_lock).
public sealed class Shop
{
    public const int LowStock = 5;
    public const int MaxStock = 10_000;

    private readonly object _lock = new();
    private readonly Product[] _products =
    {
        new("coffee", 4),
        new("tea", 3),
        new("croissant", 2),
    };
    private readonly BlockingCollection<Order> _queue = new();   // producers: sessions, consumers: workers
    private readonly List<Order> _active = new();                // waiting or being prepared
    private Session? _provider;
    private int _nextOrder = 1;

    public int Workers { get; }

    public Shop(int? stock, int workers)
    {
        var rnd = new Random();
        foreach (var p in _products)
            p.Stock = stock ?? rnd.Next(10, 51);

        Workers = Math.Max(1, workers);
        for (int i = 1; i <= Workers; i++)
        {
            int id = i;
            new Thread(() => WorkerLoop(id)) { IsBackground = true, Name = "worker " + id }.Start();
        }
    }

    public string Menu()
    {
        lock (_lock)
            return "MENU " + string.Join(", ", _products.Select(p => $"{p.Name}={p.Stock} ({p.Seconds}s)"));
    }

    // "coffee 2 tea 1" -> items. Checks names and quantities, not the stock.
    public bool TryParse(string[] words, int start, out Dictionary<Product, int> items, out string error)
    {
        items = new();
        error = "";
        int n = words.Length - start;
        if (n < 2 || n % 2 != 0)
        {
            error = "expected pairs: <product> <quantity> [<product> <quantity> ...]";
            return false;
        }
        for (int i = start; i < words.Length; i += 2)
        {
            var product = Array.Find(_products, p => p.Name.Equals(words[i], StringComparison.OrdinalIgnoreCase));
            if (product == null)
            {
                error = $"unknown product '{Cut(words[i])}', we have {string.Join(", ", _products.Select(p => p.Name))}";
                return false;
            }
            if (!int.TryParse(words[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int q) || q <= 0 || q > MaxStock)
            {
                error = $"quantity of {product.Name} must be a whole number from 1 to {MaxStock}";
                return false;
            }
            items[product] = items.GetValueOrDefault(product) + q;
            if (items[product] > MaxStock)
            {
                error = $"quantity of {product.Name} is too big";
                return false;
            }
        }
        return true;
    }

    public static string Cut(string s) => s.Length <= 20 ? s : s[..20] + "...";

    // Task 1 + 2: check AND take the stock in the same lock, so two clients can never both get the last croissant.
    public void PlaceOrder(Session client, Dictionary<Product, int> items)
    {
        string log;
        lock (_lock)
        {
            var missing = items.Where(i => i.Value > i.Key.Stock)
                               .Select(i => $"{i.Key.Name}: asked {i.Value}, left {i.Key.Stock}")
                               .ToList();
            if (missing.Count > 0)
            {
                string why = string.Join("; ", missing);
                client.Send("REFUSED " + why);
                log = "order refused: " + why;
            }
            else
            {
                foreach (var (product, q) in items)
                {
                    bool wasOk = product.Stock >= LowStock;
                    product.Stock -= q;
                    if (wasOk && product.Stock < LowStock) Alert(product);
                }
                var order = new Order(_nextOrder++, client, items);
                _active.Add(order);
                // ACCEPTED is put in the outbox before the order is in the queue,
                // so READY (sent later through the same outbox) can never overtake it.
                client.Send($"ACCEPTED order={order.Number} time={order.Seconds}s");
                _queue.Add(order);
                log = $"order #{order.Number} accepted: {order}, {order.Seconds}s";
            }
        }
        Log.Write(client.Remote, log);
    }

    // Task 3: only the provider may add stock. Same lock as orders, so no update is lost.
    public void Deliver(Session provider, Dictionary<Product, int> items)
    {
        lock (_lock)
        {
            if (_provider != provider)
            {
                provider.Send("ERROR only the provider can deliver (send HELLO provider first)");
                return;
            }
            var parts = new List<string>();
            foreach (var (product, q) in items)
            {
                int add = Math.Min(q, MaxStock - product.Stock);
                product.Stock += add;
                parts.Add($"{product.Name} +{add} = {product.Stock}");
            }
            provider.Send("DELIVERED " + string.Join(", ", parts));
            Log.Write(provider.Remote, "delivery: " + string.Join(", ", parts));
        }
    }

    public bool TrySetProvider(Session s)
    {
        lock (_lock)
        {
            if (_provider != null && _provider != s) return false;
            _provider = s;
            s.Send("OK role=provider");
            // A provider that connects late still learns what is low right now.
            foreach (var p in _products.Where(p => p.Stock < LowStock))
                s.Send($"ALERT {p.Name} is low: {p.Stock} left");
            return true;
        }
    }

    // Called under _lock. The alert goes to the provider's outbox; its writer thread sends it.
    private void Alert(Product p)
    {
        string text = $"ALERT {p.Name} is low: {p.Stock} left";
        Log.Write("shop", text + (_provider == null ? " (no provider online, will be sent when it connects)" : ""));
        _provider?.Send(text);
    }

    // Task 4: the client is gone. Its orders are cancelled, the products go back, the workers are woken up.
    public void ClientGone(Session s)
    {
        var cancelled = new List<string>();
        lock (_lock)
        {
            if (_provider == s) _provider = null;
            foreach (var order in _active.Where(o => o.Owner == s).ToList())
            {
                order.State = OrderState.Cancelled;
                foreach (var (product, q) in order.Items)
                    product.Stock = Math.Min(MaxStock, product.Stock + q);
                order.CancelSignal.Set();
                _active.Remove(order);
                cancelled.Add($"#{order.Number} ({order})");
            }
        }
        if (cancelled.Count > 0)
            Log.Write(s.Remote, "orders cancelled, products back in stock: " + string.Join(", ", cancelled));
    }

    private void WorkerLoop(int id)
    {
        foreach (var order in _queue.GetConsumingEnumerable())
        {
            lock (_lock)
            {
                if (order.State == OrderState.Cancelled) continue;
                order.State = OrderState.Preparing;
            }
            Log.Write($"worker {id}", $"preparing order #{order.Number} ({order.Seconds}s)");

            // Preparation = waiting. Wakes early if the order is cancelled.
            bool cancelled = order.CancelSignal.Wait(TimeSpan.FromSeconds(order.Seconds));

            lock (_lock)
            {
                if (cancelled || order.State == OrderState.Cancelled)
                {
                    Log.Write($"worker {id}", $"order #{order.Number} stopped, client gone");
                    continue;
                }
                order.State = OrderState.Ready;
                _active.Remove(order);
                order.Owner.Send($"READY order={order.Number}");
            }
            Log.Write($"worker {id}", $"order #{order.Number} ready");
        }
    }
}
