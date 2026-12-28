namespace QueryLens.Desktop.ViewModels;

/// <summary>Plain explanations shown when hovering a measurement or column.</summary>
public static class MetricHelp
{
    public const string TotalCpu = "Processor time this query has used, added up over all its executions and all parallel threads. It is not clock time: waiting is not counted, and parallel runs can use more CPU than the time that passed.";
    public const string AverageCpu = "Processor time one execution of this query uses on average. Total CPU divided by executions.";
    public const string AverageElapsed = "Clock time one execution takes on average, including waits such as locks and disk. Much higher than average CPU means it mostly waits.";
    public const string Executions = "How many times it ran while its plan has been cached.";
    public const string PageReads = "8 KB pages read from memory or disk (logical reads), added up over all executions. High numbers often point to scans or missing indexes.";
    public const string MemoryUsed = "Query workspace memory used for sorts and hashes, added up over all executions. It is not the memory holding table data.";

    public static string For(string label) => label switch
    {
        "Total CPU" => TotalCpu,
        "Average CPU" => AverageCpu,
        "Average elapsed" => AverageElapsed,
        "Total elapsed" => "Clock time added up over all executions, including waits.",
        "Executions" => Executions,
        "Page reads" => PageReads,
        "Average page reads" => "8 KB pages one execution reads on average, from memory or disk.",
        "Rows returned" => "Rows the statement returned or changed, added up over all executions.",
        "Rows per run" => "Rows one execution returns or changes on average. A large number can mean the application fetches more than it uses.",
        "Reads per row" => "8 KB pages read for each row returned. A high number suggests SQL Server searches much more than it needs, often a scan or a missing index. A query that totals many rows into one is naturally high.",
        "Worst elapsed" => "The longest single execution. Far above the average means it is only sometimes slow, for example from blocking or a plan that suits some values and not others.",
        "Granted (total)" => "Query workspace memory SQL Server set aside, added up over all executions. Far above what was used suggests poor row estimates.",
        "Used (total)" => MemoryUsed,
        "Spilled pages" => "Pages written to tempdb because a sort or hash did not fit in its memory, added up over all executions.",
        "Highest DOP" => "The most processors any one execution used in parallel.",
        "Last run (server time)" => "When it last ran, on the server's clock.",
        "Elapsed" => "Clock time since the current request started. Idle sessions have no running request.",
        "CPU" => "Processor time used by the current request, or by the whole session when it is idle.",
        "State" => "What the request was doing at the moment of the sample.",
        "Wait type" => "SQL Server's name for what the request is waiting on.",
        "Blocked by" => "The session holding what this one is waiting for.",
        "Physical reads" => "Pages that had to be read from disk, by the current request or the idle session.",
        "Writes" => "Pages written, by the current request or the idle session.",
        "Parallelism (DOP)" => "Processors the request is using in parallel.",
        "Open transactions" => "Transactions this session has not committed or rolled back.",
        "Requested" => "Query workspace memory the request asked for.",
        "Granted" => "Query workspace memory the request has been given. Empty while it waits.",
        "Login" => "The SQL Server login running the session.",
        "Application" => "The application name the client sent.",
        "Status" => "SQL Server's status for the request or session.",
        "Recorded" => "Query Store saved no waits for this query.",
        _ => "Time executions spent waiting on this category, added up across them."
    };
}
