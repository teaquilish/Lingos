using System.Text;

namespace LingosBotApp;

internal static class Program
{
    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;

        // Tee every console line into diagnostics/run-<stamp>.log: a failed run leaves a
        // full transcript behind, not just whatever the console happened to show.
        using var transcript = RunTranscript.Start();

        Console.WriteLine("LingosBot");
        Console.WriteLine("Automates lessons on lingos.pl using Selenium and Google Chrome.");
        Console.WriteLine();

        var config = new AppConfig();
        var credentialStore = new CredentialStore(config.CredentialFilePath);
        var secondaryStore = new CredentialStore(config.SecondaryCredentialFilePath);
        var browserFactory = new BrowserFactory();

        // First run: if no login is stored yet, set one up before showing the menu.
        EnsureCredentialsExist(credentialStore);

        // Server: skip the menu and always run Modified mode (both accounts), then exit.
        // The exit code reports whether the run finished, so cron and systemd can see a failure.
        var succeeded = RunBotAction(config, credentialStore, browserFactory, bot => bot.RunModified(
            secondaryStore,
            () => PromptForCredentials(allowBack: false, "the SECOND account")!));
        return succeeded ? 0 : 1;
    }

    private static int RunMainMenu(
        AppConfig config,
        CredentialStore credentialStore,
        CredentialStore secondaryStore,
        BrowserFactory browserFactory)
    {
        while (true)
        {
            credentialStore.TryLoad(out var current);

            Console.WriteLine();
            Console.WriteLine("=== Main menu ===");
            Console.WriteLine(current is not null ? $"Signed in as: {current.Email}" : "No account set yet.");
            Console.WriteLine($"  [{config.MinLessonCount}+]   Run lessons on the current class (auto-picks challenges)");
            Console.WriteLine($"  [U]    Usual mode  - all your classes, {config.LessonsPerClass} lessons each");
            Console.WriteLine("  [M]    Modified    - all classes on BOTH accounts");
            Console.WriteLine("  [R]    Change email / password");
            Console.WriteLine("  [Q]    Quit");
            Console.Write("> ");

            var input = (Console.ReadLine() ?? string.Empty).Trim();

            if (string.Equals(input, "Q", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Goodbye.");
                return 0;
            }

            if (string.Equals(input, "R", StringComparison.OrdinalIgnoreCase))
            {
                ChangeCredentialsMenu(credentialStore);
                continue;
            }

            if (string.Equals(input, "U", StringComparison.OrdinalIgnoreCase))
            {
                RunBotAction(config, credentialStore, browserFactory, bot => bot.RunUsual());
                continue;
            }

            if (string.Equals(input, "M", StringComparison.OrdinalIgnoreCase))
            {
                RunBotAction(config, credentialStore, browserFactory, bot => bot.RunModified(
                    secondaryStore,
                    () => PromptForCredentials(allowBack: false, "the SECOND account")!));
                continue;
            }

            if (int.TryParse(input, out var lessonCount) &&
                lessonCount >= config.MinLessonCount)
            {
                RunBotAction(config, credentialStore, browserFactory, bot => bot.Run(lessonCount));
                continue;
            }

            Console.WriteLine(
                $"Sorry, I didn't get that. Enter a number ({config.MinLessonCount} or more), or U, M, R, or Q.");
        }
    }

    /// <summary>Runs one bot action and reports whether it finished without an error.</summary>
    private static bool RunBotAction(
        AppConfig config,
        CredentialStore credentialStore,
        BrowserFactory browserFactory,
        Func<LingosBot, bool> action)
    {
        var bot = new LingosBot(config, browserFactory, credentialStore, () => PromptForCredentials(allowBack: false)!);

        try
        {
            return action(bot);
        }
        catch (Exception ex)
        {
            Console.WriteLine();
            Console.WriteLine($"Something went wrong: {ex.Message}");
            Console.WriteLine(
                $"If Chrome had started, the full error, the page and a screenshot are in {Path.Combine(AppContext.BaseDirectory, "diagnostics")}.");
            return false;
        }
    }

    // --- First-run setup -------------------------------------------------

    private static void EnsureCredentialsExist(CredentialStore credentialStore)
    {
        if (credentialStore.TryLoad(out var existing) && existing is not null)
        {
            return;
        }

        Console.WriteLine("Welcome! No login is saved yet, so let's set up your lingos.pl account.");
        var credentials = PromptForCredentials(allowBack: false)!;
        credentialStore.Save(credentials);
        Console.WriteLine($"Saved. You're set up as {credentials.Email}.");
    }

    // --- Change credentials (R) -----------------------------------------

    private static void ChangeCredentialsMenu(CredentialStore credentialStore)
    {
        while (true)
        {
            credentialStore.TryLoad(out var current);

            Console.WriteLine();
            Console.WriteLine("--- Change login ---");
            Console.WriteLine(current is not null ? $"Current email: {current.Email}" : "No login is saved yet.");
            Console.WriteLine("  [E]  Enter a new email & password");
            Console.WriteLine("  [B]  Back to the main menu (keep current login)");
            Console.Write("> ");

            var choice = (Console.ReadLine() ?? string.Empty).Trim();

            if (string.Equals(choice, "B", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("No changes made.");
                return;
            }

            if (string.Equals(choice, "E", StringComparison.OrdinalIgnoreCase))
            {
                var updated = PromptForCredentials(allowBack: true);
                if (updated is null)
                {
                    Console.WriteLine("Cancelled - your login was not changed.");
                    return;
                }

                credentialStore.Save(updated);
                Console.WriteLine($"Saved. You're now signed in as {updated.Email}.");
                return;
            }

            Console.WriteLine("Please press E or B.");
        }
    }

    // --- Shared prompts --------------------------------------------------

    private static AppCredentials? PromptForCredentials(bool allowBack, string? whichAccount = null)
    {
        Console.WriteLine();
        Console.WriteLine(whichAccount is null
            ? "Enter your lingos.pl credentials."
            : $"Enter the lingos.pl credentials for {whichAccount}.");
        if (allowBack)
        {
            Console.WriteLine("(Type B and press Enter at the email prompt to go back without changing anything.)");
        }

        string email;
        while (true)
        {
            Console.Write("Email: ");
            var input = Console.ReadLine();
            if (input is null)
            {
                throw new InvalidOperationException(
                    "The app could not read the email from standard input. Run it interactively in a terminal.");
            }

            var trimmed = input.Trim();
            if (allowBack && string.Equals(trimmed, "B", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(trimmed))
            {
                email = trimmed;
                break;
            }

            Console.WriteLine("Email cannot be empty.");
        }

        string password;
        while (true)
        {
            Console.Write("Password: ");
            password = ReadPassword();
            if (!string.IsNullOrEmpty(password))
            {
                break;
            }

            Console.WriteLine("Password cannot be empty.");
        }

        Console.WriteLine();
        return new AppCredentials(email, password);
    }

    private static string ReadPassword()
    {
        if (Console.IsInputRedirected)
        {
            return Console.ReadLine() ?? throw new InvalidOperationException(
                "The app could not read the password from standard input. Run it interactively in a terminal.");
        }

        var builder = new StringBuilder();

        while (true)
        {
            var keyInfo = Console.ReadKey(intercept: true);

            if (keyInfo.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                break;
            }

            if (keyInfo.Key == ConsoleKey.Backspace)
            {
                if (builder.Length > 0)
                {
                    builder.Length--;
                }

                continue;
            }

            if (!char.IsControl(keyInfo.KeyChar))
            {
                builder.Append(keyInfo.KeyChar);
            }
        }

        return builder.ToString();
    }

    // --- Run transcript --------------------------------------------------

    /// <summary>
    /// Tees every console line to the real console and to the run's log file, so a failed run
    /// leaves a full transcript behind. One file per process; <see cref="Dispose"/> restores
    /// the console and flushes the file.
    /// </summary>
    private sealed class RunTranscript : TextWriter
    {
        private readonly TextWriter _console;
        private readonly StreamWriter _file;

        private RunTranscript(TextWriter console, StreamWriter file)
        {
            _console = console;
            _file = file;
        }

        /// <summary>Redirects console output into the run log and returns the transcript to dispose at exit.</summary>
        public static RunTranscript Start()
        {
            var folder = Path.Combine(AppContext.BaseDirectory, "diagnostics");
            Directory.CreateDirectory(folder);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var console = Console.Out;
            var file = new StreamWriter(
                Path.Combine(folder, $"run-{stamp}.log"), append: false, new UTF8Encoding(false));
            var transcript = new RunTranscript(console, file);
            Console.SetOut(transcript);
            return transcript;
        }

        public override Encoding Encoding => _console.Encoding;

        public override void Write(char value)
        {
            _console.Write(value);
            _file.Write(value);
        }

        public override void Write(string? value)
        {
            _console.Write(value);
            _file.Write(value);
        }

        public override void WriteLine()
        {
            _console.WriteLine();
            _file.WriteLine();
        }

        public override void WriteLine(string? value)
        {
            _console.WriteLine(value);
            _file.WriteLine(value);
        }

        public override void Flush()
        {
            _console.Flush();
            _file.Flush();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Console.SetOut(_console);
                _file.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
