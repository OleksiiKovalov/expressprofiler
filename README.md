# ExpressProfiler

[![CodeQL](https://github.com/OleksiiKovalov/expressprofiler/actions/workflows/codeql-analysis.yml/badge.svg)](https://github.com/OleksiiKovalov/expressprofiler/actions/workflows/codeql-analysis.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

ExpressProfiler (also known as SqlExpress Profiler) is a small, fast replacement for SQL Server Profiler with a basic GUI.
It works with both Express and non-Express editions of SQL Server, including LocalDB, and needs no installation: it is a single executable.

The project started on CodePlex in 2009 and moved here when CodePlex was shut down.

## Features

- Traces the basic set of events:
  - `SQL:BatchStarting` / `SQL:BatchCompleted`
  - `RPC:Starting` / `RPC:Completed`
  - `SP:StmtStarting` / `SP:StmtCompleted`
  - `SQL:StmtStarting` / `SQL:StmtCompleted`
  - `Audit Login` / `Audit Logout`, `ExistingConnection`
  - `User Error Message`
  - `Blocked Process Report`
- Selectable columns: Event Class, Text Data, Login, CPU, Reads, Writes, Duration, SPID, Start/End time, Database, Object, Application and Host name.
- Server-side filters on most data columns, and filtering of events that are already captured.
- T-SQL syntax highlighting of the selected event.
- Find in the Text Data column (next/previous, case-sensitive, whole word, wrap around).
- Sorting by any column.
- Copy all or selected events to the clipboard as XML or in Excel format, and save all events to an Excel XML file.
- "Stay on top" and "Transparent" window modes.

## Requirements

- Windows with .NET Framework 4.8.
- A login with the `ALTER TRACE` permission on the server (or `sysadmin`).

ExpressProfiler uses the SQL Trace API (`sp_trace_create` and related procedures). SQL Trace is deprecated by Microsoft in favor of Extended Events, but it is still available in current SQL Server versions. It is not available in Azure SQL Database.

## Usage

Start `ExpressProfiler.exe`, enter the server name, choose Windows or SQL Server authentication and press **Start trace**. Use **Run with filters** to choose events, columns and filters before the trace starts.

### Command-line parameters

Command-line parameters set the default values of the GUI.

| Parameter | Meaning |
|---|---|
| `-server`, `-s` `<server name>` | Server to connect to (default `.\sqlexpress`) |
| `-user`, `-u` `<user name>` | SQL Server login; without it Windows authentication is used |
| `-password`, `-p` `<password>` | Password of the SQL Server login |
| `-maxevents`, `-m` `<value>` | Maximum number of events in the event list (1000 by default) |
| `-duration`, `-d` `<milliseconds>` | Show only events that ran longer than the value |
| `-start` | Start profiling immediately |

Events are switched on with `-batchstarting`, `-batchcompleted`, `-rpcstarting`, `-rpccompleted`, `-spstmtstarting`, `-spstmtcompleted`, `-loginlogout` and `-existingconnection`.

Filters take a condition and a value: `-<column> <condition> <value>`.

| Columns | Conditions |
|---|---|
| `-cpu`, `-reads`, `-writes`, `-spid`, `-duration` (milliseconds) | `eq` (`=`), `ne` (`!=`, `<>`), `ge` (`>`), `le` (`<`) |
| `-databasename`, `-loginname`, `-hostname`, `-applicationname`, `-textdata` | `like`, `notlike`; the value is a T-SQL `LIKE` pattern, for example `%select%` |

Example:

```
ExpressProfiler.exe -server .\SQLEXPRESS -batchcompleted -rpccompleted -databasename like MyDatabase -reads ge 1000 -start
```

If ExpressProfiler is killed or crashes, its trace keeps running on the server until the trace is closed manually (`sp_trace_setstatus`) or the server is restarted.

A password given on the command line is visible to other processes on the machine. Prefer Windows authentication where you can.

## Building

Open `ExpressProfiler.sln` in Visual Studio 2019 or later, or build from the command line:

```
msbuild ExpressProfiler.sln -restore /p:Configuration=Release
```

The build needs the .NET Framework 4.8 targeting pack and produces `src\ExpressProfiler\bin\Release\ExpressProfiler.exe`.

## Credits

- Find options, wrap-around search, column sorting, filtering of captured events and Excel XML export were contributed as patches by the CodePlex community.
- Filter icon by [Turbomilk](http://turbomilk.com/), used under the [Creative Commons Attribution 3.0](http://creativecommons.org/licenses/by/3.0/) license.

## License

[MIT](LICENSE). Copyright © 2009-2026 Oleksii Kovalov.
