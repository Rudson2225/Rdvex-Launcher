using Microsoft.Extensions.Options;

namespace RedeNerd.Infrastructure.Options;

/// <summary>
/// Adapts a plain validation function to the options pipeline.
///
/// The alternative is three near-identical <see cref="IValidateOptions{TOptions}"/>
/// classes whose only content is a call to a static method. This keeps the rule
/// where it belongs — next to the options it constrains — while still failing the
/// host at startup with every problem listed, instead of on first use.
/// </summary>
internal sealed class DelegateValidateOptions<TOptions> : IValidateOptions<TOptions>
    where TOptions : class
{
    private readonly Func<TOptions, ValidateOptionsResult> _validate;

    public DelegateValidateOptions(Func<TOptions, ValidateOptionsResult> validate) => _validate = validate;

    public ValidateOptionsResult Validate(string? name, TOptions options) => _validate(options);
}
