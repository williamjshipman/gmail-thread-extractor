# gmail-thread-extractor

![CI](https://github.com/williamjshipman/gmail-thread-extractor/actions/workflows/ci.yml/badge.svg?branch=main)
[![Line coverage](https://williamjshipman.github.io/gmail-thread-extractor/badge_linecoverage.svg)](https://williamjshipman.github.io/gmail-thread-extractor/)

Export Gmail conversations to a compressed TAR archive. Each thread gets its own folder, with one `.eml` file per message. The extractor opens **All Mail** read-only over IMAP and never deletes messages.

A Gmail search query selects the messages that identify the threads. An optional label narrows that search using AND. For each matching thread, the extractor then downloads all its messages available in All Mail, including replies that do not match the initial filter.

## Before you start

- Install a .NET SDK that can build `net9.0` and the .NET 9 runtime. A newer major runtime alone does not satisfy the [default .NET runtime selection rules](https://learn.microsoft.com/en-us/dotnet/core/versions/selection).
- Use a Gmail account with IMAP access and a [Google app password](https://myaccount.google.com/apppasswords). The examples prompt for your email address and app password if the configuration does not supply them.
- Choose an existing, private output directory. Allow space for the new archive alongside any existing copy. LZMA and XZ also need space for an uncompressed TAR in the system temporary directory.

## Build and run

### Windows (PowerShell)

```powershell
git clone https://github.com/williamjshipman/gmail-thread-extractor.git
Set-Location .\gmail-thread-extractor
dotnet build --configuration Release
dotnet run --project .\src\GMailThreadExtractor --configuration Release -- --help
```

### Linux, Unix and macOS (Bash or Zsh)

```bash
git clone https://github.com/williamjshipman/gmail-thread-extractor.git
cd ./gmail-thread-extractor
dotnet build --configuration Release
dotnet run --project ./src/GMailThreadExtractor --configuration Release -- --help
```

Run the remaining commands from the repository root. Change the search query to suit your mailbox. These examples write `threads.tar.gz` and prompt for missing credentials. Avoid putting an app password in your shell history.

**Windows (PowerShell)**

```powershell
dotnet run --project .\src\GMailThreadExtractor --configuration Release -- --search "from:sender@example.com" --output "$PWD\threads.tar.gz" --compression gzip
```

**Linux, Unix and macOS (Bash or Zsh)**

```bash
dotnet run --project ./src/GMailThreadExtractor --configuration Release -- --search "from:sender@example.com" --output "$PWD/threads.tar.gz" --compression gzip
```

## Archive completion and errors

**A failed message stops the export.** After any applicable retries, a failure to fetch, prepare or write a message logs an error and returns a nonzero exit code. The error identifies the operation, the thread title and ID, the message subject and IMAP UID, and the underlying cause. The first nonblank subject in the thread supplies its title. When metadata is missing, the error reports the identifiers available.

For example, a failed download might report the following.

```text
Failed while fetching message "Re: ticket change" (UID 28) in thread "Travel plans" (ID 678): Message no longer available
```

The extractor writes a temporary file in the output directory and moves it into place only after the archive closes successfully. A successful run replaces an existing archive at the same path. A failed message leaves any earlier archive unchanged. An empty search result can produce an empty archive.

The extractor restricts the temporary files to the current user using Windows ACLs or Unix mode `0600`. The completed archive is moved from that restricted file. Compression does not encrypt your email.

**Before deleting anything from Gmail**, check the exit code, open the archive and verify it contains the messages you expected. An older file may still be present after a failed run.

## Options

Provide both a search query and an output path, either on the command line or in the configuration file.

| Option | JSON key | Behaviour |
|---|---|---|
| `--search` | `search` | Required Gmail query, up to 1,000 characters. |
| `--output` | `output` | Required archive path. The extractor adjusts the suffix for the selected format. |
| `--label` | `label` | Optional additional filter on the initial search. |
| `--email` | `email` | Gmail address. Prompts interactively if omitted. |
| `--password` | `password` | Google app password. Prompts without echoing if omitted. |
| `--compression` | `compression` | Case-insensitive. Choose `lzma` (default, `.tar.lzma`), `xz` (`.tar.xz`), `gzip` (`.tar.gz`) or `bzip2` (`.tar.bz2`). |
| `--timeout` | `timeoutMinutes` | IMAP timeout in minutes, 1–60. Defaults to 5. |
| `--max-message-size` | `maxMessageSizeMB` | Serialization threshold in MB, 1–1,000. Defaults to 10. |
| `--config` | — | Path to a JSON configuration file. |

With redirected input, supply both credentials in advance. The extractor retrieves each message before applying the size threshold. Larger messages stream into the TAR during serialization. The threshold does not limit the size of messages downloaded or total memory usage.

## Configuration

Save the following as `config.json` in the repository root to use interactive credential prompts. The [example configuration](config.example.json) also shows the optional credential fields. If you store a password in JSON, restrict access to that file and keep it out of version control.

```json
{
  "search": "from:sender@example.com",
  "label": "Important",
  "output": "important-threads.tar.xz",
  "compression": "xz",
  "timeoutMinutes": 5,
  "maxMessageSizeMB": 10
}
```

**Windows (PowerShell)**

```powershell
dotnet run --project .\src\GMailThreadExtractor --configuration Release -- --config "$PWD\config.json"
```

**Linux, Unix and macOS (Bash or Zsh)**

```bash
dotnet run --project ./src/GMailThreadExtractor --configuration Release -- --config "$PWD/config.json"
```

Without `--config`, the extractor uses the first existing file in this order.

1. `config.json` in the current working directory
2. `gmail-extractor.json` in the current working directory
3. `.gmail-extractor.json` in the user's home directory

JSON comments and trailing commas are accepted. The file must pass validation before command-line values can override it. Relative output paths resolve from the process working directory.

## Testing

The xUnit tests use mock IMAP responses and temporary files. They cover message failures, archive contents, compression, configuration, retries and file permissions. No Gmail account is needed.

**Windows (PowerShell)**

```powershell
dotnet test .\gmail-thread-extractor.sln --configuration Release
dotnet test .\test\ArchivalSupport.Tests --configuration Release
dotnet test .\test\GMailThreadExtractor.Tests --configuration Release
```

**Linux, Unix and macOS (Bash or Zsh)**

```bash
dotnet test ./gmail-thread-extractor.sln --configuration Release
dotnet test ./test/ArchivalSupport.Tests --configuration Release
dotnet test ./test/GMailThreadExtractor.Tests --configuration Release
```

## Continuous integration

GitHub Actions builds in Release mode and runs the tests for pushes to `main` and pull requests targeting `main`. Test results and coverage reports are available as workflow artifacts. Only successful builds and tests on `main` trigger deployment of the [coverage report](https://williamjshipman.github.io/gmail-thread-extractor/) and its badges to GitHub Pages.

To enable publishing, select **GitHub Actions** under **Settings → Pages → Build and deployment**. To refresh the report without a new commit, run the **CI** workflow manually on `main`.

## Project structure

- `src/GMailThreadExtractor` handles the CLI, configuration, retries and Gmail IMAP operations.
- `src/ArchivalSupport` writes messages, generates portable names and compresses archives.
- `src/Shared` provides logging, error handling and file permission helpers.
- `test/` contains the corresponding xUnit test projects.

## Roadmap

- [ ] Add support for the `.7z` archive format.
- [ ] Add OAuth2 authentication.

## Contributing

Please open an issue for bugs, suggestions or feature requests. Contributions via pull requests are welcome. Response times may vary as this is a side project.

## License

This project is licensed under the [MIT License](LICENSE).
