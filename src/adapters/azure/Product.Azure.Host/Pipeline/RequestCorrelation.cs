using System;
using System.Globalization;
using System.Threading;
using Microsoft.AspNetCore.Http;

namespace Product.Azure.Host;

/// <summary>
/// The source of request correlation IDs. One value per HTTP request: the same value goes to the MCP envelope, the Audit
/// Entry, telemetry, the <c>X-Correlation-Id</c> response header and the Azure SQL session context.
/// </summary>
public interface IRequestCorrelation
{
    /// <summary>A new correlation ID.</summary>
    string Next();
}

/// <summary>The default correlation source, and a repeatable one for tests.</summary>
public sealed class RequestCorrelation : IRequestCorrelation
{
    private readonly Func<string> _next;

    /// <summary>The default source: <c>req-</c> and a random GUID in the N format.</summary>
    public RequestCorrelation()
        : this(() => "req-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture))
    {
    }

    private RequestCorrelation(Func<string> next)
    {
        _next = next;
    }

    /// <inheritdoc />
    public string Next()
    {
        return _next();
    }

    /// <summary>
    /// A repeatable source for tests: the prefix and a running number in six digits (<c>mcp-000001</c>), the same values
    /// as the MCP core's own sequential source.
    /// </summary>
    public static IRequestCorrelation Sequential(string prefix = "mcp-")
    {
        long sequence = 0;
        return new RequestCorrelation(() => prefix + Interlocked.Increment(ref sequence).ToString("D6", CultureInfo.InvariantCulture));
    }
}

/// <summary>What the product pipeline knows about the current HTTP request.</summary>
public static class ProductRequest
{
    /// <summary>The response header that carries the request's correlation ID.</summary>
    public const string CorrelationHeader = "X-Correlation-Id";

    private const string CorrelationKey = "Product.CorrelationId";
    private const string CallerKey = "Product.Caller";
    private const string ContextKey = "Product.CallContext";
    private const string DeferredKey = "Product.DeferredCallContext";

    /// <summary>The request's correlation ID. Made on first use when the caller-context middleware did not run.</summary>
    public static string CorrelationId(HttpContext context)
    {
        if (context == null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        if (context.Items.TryGetValue(CorrelationKey, out object? value) && value is string id)
        {
            return id;
        }

        string made = ((IRequestCorrelation?)context.RequestServices.GetService(typeof(IRequestCorrelation)) ?? new RequestCorrelation()).Next();
        context.Items[CorrelationKey] = made;
        return made;
    }

    /// <summary>The mapped caller of the request, or null when it is not signed in.</summary>
    public static CallerClaims? Caller(HttpContext context)
    {
        if (context == null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        if (context.Items.TryGetValue(CallerKey, out object? value))
        {
            return value as CallerClaims;
        }

        var mapper = (ICallerMapper?)context.RequestServices.GetService(typeof(ICallerMapper));
        CallerClaims? caller = mapper?.Map(context.User);
        context.Items[CallerKey] = caller;
        return caller;
    }

    /// <summary>The store call context the middleware entered for this request, or null.</summary>
    public static Product.Azure.Stores.StoreCallContext? CallContext(HttpContext context)
    {
        return context != null && context.Items.TryGetValue(ContextKey, out object? value) ? value as Product.Azure.Stores.StoreCallContext : null;
    }

    internal static void SetCorrelationId(HttpContext context, string correlationId)
    {
        context.Items[CorrelationKey] = correlationId;
    }

    internal static void SetCaller(HttpContext context, CallerClaims? caller)
    {
        context.Items[CallerKey] = caller;
    }

    internal static void SetCallContext(HttpContext context, Product.Azure.Stores.StoreCallContext callContext)
    {
        context.Items[ContextKey] = callContext;
    }

    /// <summary>
    /// True when the caller context middleware left the store call context, and the request count, to the route (a claims
    /// poll of the approval runner with a work signal on, <see cref="RunnerPoll"/>), and the route has not entered it yet.
    /// </summary>
    public static bool CallContextDeferred(HttpContext context)
    {
        return context != null && context.Items.ContainsKey(DeferredKey);
    }

    // The middleware leaves the store call context to the route: the factory reads the store, so it runs only when the
    // route goes on to the store.
    internal static void DeferCallContext(HttpContext context, Func<Product.Azure.Stores.StoreCallContext> factory)
    {
        context.Items[DeferredKey] = factory;
    }

    // Makes and enters the deferred store call context, once. Null when none was deferred (the middleware entered it).
    internal static IDisposable? EnterDeferredCallContext(HttpContext context)
    {
        if (!context.Items.TryGetValue(DeferredKey, out object? value) || value is not Func<Product.Azure.Stores.StoreCallContext> factory)
        {
            return null;
        }

        context.Items.Remove(DeferredKey);
        Product.Azure.Stores.StoreCallContext full = factory();
        SetCallContext(context, full);
        return Product.Azure.Stores.StoreCallContext.Enter(full);
    }
}
