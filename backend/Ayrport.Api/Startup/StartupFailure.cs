using Microsoft.Extensions.Options;

namespace Ayrport.Api.Startup;

public static class StartupFailure
{
    /// <summary>
    /// One line for a startup that failed: the exception's message and its inner ones, outermost first, with every
    /// failed setting of an aggregate.
    /// </summary>
    public static string Describe(Exception exception)
    {
        var messages = new List<string>();
        Collect(exception);
        return (messages.Count == 0 ? exception.GetType().Name : string.Join(": ", messages)) + ".";

        void Collect(Exception? current)
        {
            for (; current is not null; current = current.InnerException)
            {
                if (current is AggregateException aggregate)
                {
                    foreach (var inner in aggregate.InnerExceptions)
                        Collect(inner);
                    return;
                }
                var message = current is OptionsValidationException invalid
                    ? string.Join("; ", invalid.Failures.Select(Line))
                    : Line(current.Message);
                if (message.Length > 0 && !messages.Contains(message))
                    messages.Add(message);
            }
        }

        static string Line(string text) =>
            string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim().TrimEnd('.');
    }
}
