using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.Data.SqlClient;

namespace Product.Azure.Stores.SqlServer;

// Retries of transient Azure SQL failures, as Microsoft's guidance for Azure SQL Database describes them: a database that
// moves during a failover, scaling or an update answers errors such as 40613 or 40197 for up to about a minute, and the
// client opens a fresh connection and tries again. The first retry waits at least 5 seconds, each later one twice as
// long, up to 60 seconds, plus up to a quarter more at random so many clients do not retry at once.
//
// A failure is one of three kinds (Classify): transient (an error number in TransientErrorNumbers), a broken connection
// (an error of number 0 and class 20 or more, which a failover returned at the moment it cut the connection), or
// neither. Each call site of the store names its rule (StoreRetryRule), and ShouldRetry decides:
// - Read: every read, and the version read of the schema check. A transient failure is retried, at the open or after
//   it. A broken connection is retried only after the connection opened (setting the session context counts as after
//   the open): on Linux the client's managed network layer reports many failures to connect as number 0, class 20, so
//   retrying one at the open would spend every retry on a server that refuses or is misconfigured. A read changes
//   nothing, so trying it again on a fresh connection is safe.
// - Commit: a whole commit (IRowDatabase.Apply) takes the read rule while the failure came before the transaction was
//   told to commit: the server rolls back a transaction whose connection drops before its commit, so nothing was
//   written. A failure during the commit itself is never retried, since the transaction may have committed; the store
//   answers it as StoreCommitOutcomeUnknownException.
// - OpenOnly: a counter increment, a record number, an outbox update and a seed bundle insert run one statement that
//   commits on its own; only their connection open (and its session context) is retried, on a transient failure
//   only. A failure after the statement was sent, a broken connection included, goes to the caller at once, since the
//   statement may have been applied (a second increment would count twice).
// Before it retries a broken connection, the store clears its connection pool once, since after a failover every
// pooled connection is dead. The engine's own retry of a StoreConflictException then decides, as for any conflict.
public sealed class SqlTransientRetry
{
    // Microsoft's guidance: no retry sooner than 5 seconds after a transient failure, and no wait longer than 60.
    public static readonly TimeSpan DefaultFirstDelay = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(60);
    public const int DefaultRetries = 3;
    public const int MaxRetries = 10;

    // The error numbers SqlClient's own retry providers treat as transient (SqlConfigurableRetryFactory), plus the
    // connection drops the earlier transient fault handling block retried: 64, 10053 and 10054.
    public static readonly IReadOnlyCollection<int> TransientErrorNumbers = new SortedSet<int>(SqlConfigurableRetryFactory.BaselineTransientErrors.Concat(new[] { 64, 10053, 10054 }));

    private readonly Action<TimeSpan> _sleep;
    private readonly Func<double> _random;
    private readonly Func<Exception, bool> _isTransient;

    public SqlTransientRetry(int retries = DefaultRetries, TimeSpan? firstDelay = null, Action<TimeSpan>? sleep = null, Func<double>? random = null, Func<Exception, bool>? isTransient = null)
    {
        if (retries < 0 || retries > MaxRetries)
        {
            throw new ArgumentOutOfRangeException(nameof(retries), "Transient retries are 0 to " + MaxRetries + ".");
        }

        TimeSpan first = firstDelay ?? DefaultFirstDelay;
        if (first < TimeSpan.Zero || first > MaxDelay)
        {
            throw new ArgumentOutOfRangeException(nameof(firstDelay), "The first retry delay is 0 to 60 seconds.");
        }

        Retries = retries;
        FirstDelay = first;
        _sleep = sleep ?? Thread.Sleep;
        _random = random ?? Random.Shared.NextDouble;
        _isTransient = isTransient ?? IsTransient;
    }

    // How many times a failed attempt is tried again; 0 turns retries off.
    public int Retries { get; }

    public TimeSpan FirstDelay { get; }

    // True for a SqlException that carries a transient error number.
    public static bool IsTransient(Exception exception)
    {
        return exception is SqlException sql && sql.Errors.Cast<SqlError>().Any(e => IsTransientNumber(e.Number));
    }

    public static bool IsTransientNumber(int number)
    {
        return TransientErrorNumbers.Contains(number);
    }

    // The class from which SQL Server reports a fatal error that ends the connection.
    public const byte BrokenConnectionClass = 20;

    // True when one of the errors has number 0 and class 20 or more: the error the client reports when the connection
    // breaks under it (measured at a planned failover on 2026-12-01). An error with a number of its own is not one,
    // whatever its class.
    public static bool IsBrokenConnection(IEnumerable<(int Number, byte Class)> errors)
    {
        if (errors == null)
        {
            throw new ArgumentNullException(nameof(errors));
        }

        return errors.Any(e => e.Number == 0 && e.Class >= BrokenConnectionClass);
    }

    // True for a SqlException whose errors IsBrokenConnection reads as a broken connection.
    public static bool IsBrokenConnection(Exception exception)
    {
        return exception is SqlException sql && IsBrokenConnection(sql.Errors.Cast<SqlError>().Select(e => (e.Number, e.Class)));
    }

    // The kind of a failure: transient by this policy's test (IsTransient unless the constructor was given another),
    // else a broken connection, else neither.
    public SqlFailureKind Classify(Exception exception)
    {
        if (exception == null)
        {
            throw new ArgumentNullException(nameof(exception));
        }

        return _isTransient(exception) ? SqlFailureKind.Transient : IsBrokenConnection(exception) ? SqlFailureKind.BrokenConnection : SqlFailureKind.Other;
    }

    // Whether a call site with this rule tries again after a failure of this kind. opened: the connection's Open()
    // had returned when it failed. committing: the transaction had been told to commit.
    public static bool ShouldRetry(StoreRetryRule rule, SqlFailureKind kind, bool opened, bool committing)
    {
        if (committing || kind == SqlFailureKind.Other)
        {
            return false;
        }

        if (kind == SqlFailureKind.Transient)
        {
            return true;
        }

        return opened && rule != StoreRetryRule.OpenOnly;
    }

    // The wait before retry number (1 for the first): FirstDelay times 2^(retry - 1), at most 60 seconds, plus up to a
    // quarter more at random (still at most 60 seconds).
    public TimeSpan DelayBefore(int retry)
    {
        if (retry < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(retry), "Retries count from 1.");
        }

        double baseMs = Math.Min(MaxDelay.TotalMilliseconds, FirstDelay.TotalMilliseconds * Math.Pow(2, Math.Min(retry - 1, 30)));
        double random = Math.Max(0, Math.Min(1, _random()));
        return TimeSpan.FromMilliseconds(Math.Min(MaxDelay.TotalMilliseconds, baseMs * (1 + 0.25 * random)));
    }

    // Runs the attempt, and runs it again after a wait while it throws a transient failure that retryable still allows,
    // up to Retries more times. Any other exception, and the last transient one, goes to the caller unchanged.
    public T Run<T>(Func<T> attempt, Func<Exception, bool>? retryable = null)
    {
        if (attempt == null)
        {
            throw new ArgumentNullException(nameof(attempt));
        }

        for (int retry = 1; ; retry++)
        {
            try
            {
                return attempt();
            }
            catch (Exception e) when (retry <= Retries && _isTransient(e) && (retryable == null || retryable(e)))
            {
                _sleep(DelayBefore(retry));
            }
        }
    }

    public void Run(Action attempt, Func<Exception, bool>? retryable = null)
    {
        if (attempt == null)
        {
            throw new ArgumentNullException(nameof(attempt));
        }

        Run<bool>(() =>
        {
            attempt();
            return true;
        }, retryable);
    }

    // Runs the attempt, and runs it again after a wait while retryable allows the failure, up to Retries more times;
    // retryable alone decides, so the caller classifies (the store's call sites, through ShouldRetry). beforeRetry runs
    // before each wait. Any other exception, and the last allowed one, goes to the caller unchanged.
    public T RunWhen<T>(Func<T> attempt, Func<Exception, bool> retryable, Action<Exception>? beforeRetry = null)
    {
        if (attempt == null)
        {
            throw new ArgumentNullException(nameof(attempt));
        }

        if (retryable == null)
        {
            throw new ArgumentNullException(nameof(retryable));
        }

        for (int retry = 1; ; retry++)
        {
            try
            {
                return attempt();
            }
            catch (Exception e) when (retry <= Retries && retryable(e))
            {
                beforeRetry?.Invoke(e);
                _sleep(DelayBefore(retry));
            }
        }
    }
}

// What a failure is to the store's retry rules (SqlTransientRetry.Classify).
public enum SqlFailureKind
{
    Other,
    Transient,
    BrokenConnection,
}

// The rule a call site of the store names (SqlTransientRetry.ShouldRetry).
public enum StoreRetryRule
{
    // A read, and the schema check's version read.
    Read,

    // A whole commit: the read rule before the transaction is told to commit, never after.
    Commit,

    // A statement that commits on its own: only the open, on a transient failure.
    OpenOnly,
}
