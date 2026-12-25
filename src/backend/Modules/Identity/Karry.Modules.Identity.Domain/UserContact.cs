using System.Text.RegularExpressions;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Identity.Domain;

/// <summary>How an office user is reached: an e-mail address (lower-cased) or a phone number (E.164), exactly one.</summary>
public sealed partial record UserContact(string? Email, string? Phone)
{
    /// <summary>The contact as stored, or the validation error.</summary>
    public static Result<UserContact> Of(string? email, string? phone)
    {
        var mail = string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant();
        var number = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();
        return Problem(mail, number) is { } problem ? problem : new UserContact(mail, number);
    }

    /// <summary>Exactly one of an e-mail address and a phone number, in its format.</summary>
    private static Error? Problem(string? mail, string? number)
    {
        if ((mail is null) == (number is null))
        {
            return Error.Validation("identity.contact_required", "Invite by e-mail or by phone number (exactly one).");
        }

        if (mail is not null && !IsEmail(mail))
        {
            return Error.Validation("identity.email_invalid", "The e-mail address is not valid.");
        }

        return number is not null && !PhonePattern().IsMatch(number)
            ? Error.Validation("identity.phone_invalid", "The phone number must be in international format, e.g. +21612345678.")
            : null;
    }

    private static bool IsEmail(string mail) => mail.Length <= 254 && EmailPattern().IsMatch(mail);

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"^\+[1-9][0-9]{7,14}$")]
    private static partial Regex PhonePattern();
}
