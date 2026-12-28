namespace Packboat.Client;

/// <summary>Why something didn't work, such as a failed build, a missing setting or a missing permission.</summary>
/// <param name="Code">What is wrong, for programs, such as build-failed. It never changes.</param>
/// <param name="Message">What is wrong, for people. The wording can change.</param>
public sealed record Error(string Code, string Message);

/// <summary>
/// What a call gave: a <see cref="Success{T}"/> or a <see cref="Failure{T}"/>. Use <see cref="Match"/> to handle both, or OrThrow in a script.
/// C# doesn't warn when you ignore a result, so end every chain with one of them.
/// On .NET 11, a switch over both of them is complete.
/// </summary>
#if NET11_0_OR_GREATER
public closed record Result<T>
#else
public abstract record Result<T>
#endif
{
    private protected Result() { }

    /// <summary>Handles both outcomes.</summary>
    public TOut Match<TOut>(Func<T, TOut> success, Func<Error, TOut> failure) => this is Success<T> { Value: var value } ? success(value) : failure(((Failure<T>)this).Error);

    /// <summary>Handles both outcomes, without a value for afterwards. Nobody waits for an async lambda here, so make both of them async or none.</summary>
    public void Match(Action<T> success, Action<Error> failure)
    {
        if (this is Success<T> { Value: var value }) success(value);
        else failure(((Failure<T>)this).Error);
    }

    /// <summary>Goes on with the next call, unless this one failed. Then the failure is the result of the whole chain.</summary>
    public Task<Result<TNext>> Then<TNext>(Func<T, Task<Result<TNext>>> next) => Match(next, error => Task.FromResult<Result<TNext>>(new Failure<TNext>(error)));

    /// <summary>Gives the value, or throws a <see cref="PackboatException"/>.</summary>
    public T OrThrow() => Match(value => value, error => throw new PackboatException(error));
}

/// <summary>It worked.</summary>
/// <param name="Value">What the call gave.</param>
public sealed record Success<T>(T Value) : Result<T>;

/// <summary>It didn't work, and Packboat says why.</summary>
/// <param name="Error">The reason.</param>
public sealed record Failure<T>(Error Error) : Result<T>;

/// <summary>Ends a chain by yourself.</summary>
public static class Result
{
    /// <summary>Stops a chain inside Then, such as when a person has to look first: return Result.Fail&lt;SavedApplication&gt;("look-first", "..."). In an async lambda, await it.</summary>
    /// <typeparam name="T">What the next call would have given.</typeparam>
    /// <param name="code">What is wrong, for programs.</param>
    /// <param name="message">What is wrong, for people.</param>
    public static Task<Result<T>> Fail<T>(string code, string message) => Task.FromResult<Result<T>>(new Failure<T>(new(code, message)));
}

/// <summary>Makes chains of calls that you await once, at the end.</summary>
public static class ResultTasks
{
    /// <summary>Handles both outcomes.</summary>
    public static async Task<TOut> Match<T, TOut>(this Task<Result<T>> result, Func<T, TOut> success, Func<Error, TOut> failure) => (await result.ConfigureAwait(false)).Match(success, failure);

    /// <summary>Handles both outcomes with async code.</summary>
    public static async Task<TOut> Match<T, TOut>(this Task<Result<T>> result, Func<T, Task<TOut>> success, Func<Error, Task<TOut>> failure) =>
        await (await result.ConfigureAwait(false)).Match(success, failure).ConfigureAwait(false);

    /// <summary>Handles both outcomes with async code, without a value for afterwards.</summary>
    public static async Task Match<T>(this Task<Result<T>> result, Func<T, Task> success, Func<Error, Task> failure) => await (await result.ConfigureAwait(false)).Match(success, failure).ConfigureAwait(false);

    /// <summary>Handles both outcomes, without a value for afterwards. Nobody waits for an async lambda here, so make both of them async or none.</summary>
    public static async Task Match<T>(this Task<Result<T>> result, Action<T> success, Action<Error> failure) => (await result.ConfigureAwait(false)).Match(success, failure);

    /// <summary>Goes on with the next call, unless this one failed. Then the failure is the result of the whole chain.</summary>
    public static async Task<Result<TNext>> Then<T, TNext>(this Task<Result<T>> result, Func<T, Task<Result<TNext>>> next) => await (await result.ConfigureAwait(false)).Then(next).ConfigureAwait(false);

    /// <summary>Gives the value, or throws a <see cref="PackboatException"/>.</summary>
    public static async Task<T> OrThrow<T>(this Task<Result<T>> result) => (await result.ConfigureAwait(false)).OrThrow();
}

/// <summary>
/// Something that a program can't handle by itself: a key that Packboat doesn't accept, a request that it can't read, or an error inside Packboat.
/// OrThrow also uses it for every other failure. When Packboat can't be reached at all, you get an <see cref="HttpRequestException"/>.
/// </summary>
public sealed class PackboatException(Error error) : Exception($"{error.Message} ({error.Code})")
{
    /// <summary>The reason.</summary>
    public Error Error { get; } = error;
}
