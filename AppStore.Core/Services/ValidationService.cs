using System;
using System.Globalization;
using System.Linq;
using System.Net.Mail;
using System.Text.RegularExpressions;

namespace Project.Services;

/// <summary>Returns a localization key, or null for a valid field.</summary>
public static class ValidationService
{
    public static bool TryNumber(string input, out double value) =>
        double.TryParse(input.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    public static string? Check(string field, string? input, string? password = null)
    {
        var raw = input ?? string.Empty;
        var text = raw.Trim();
        if (raw.Contains('\0')) return "FieldInvalid";
        switch (field)
        {
            case "RegisterLogin":
                return text.Length switch
                {
                    0 => "RegisterErrorLoginRequired",
                    < 3 => "RegisterErrorLoginShort",
                    > 32 => "RegisterErrorLoginLong",
                    _ => null
                };
            case "NewPassword":
                return raw.Length < 8 ? "RegisterErrorPasswordShort" : null;
            case "Confirm":
                return raw.Length == 0 || raw != password ? "RegisterErrorPasswordMismatch" : null;
            case "Password":
                return raw.Length == 0 ? "FieldRequired" : null;
            case "Login": case "ShortName":
                return text.Length == 0 ? "FieldRequired" : null;
            case "FirstName": case "LastName": case "Country":
                return raw.Length > 80 ? "FieldLimit80" : null;
            case "Developer":
                return raw.Length > 120 ? "FieldLimit120" : null;
            case "Email":
                if (raw.Length > 120) return "FieldLimit120";
                return raw.Length == 0 || (MailAddress.TryCreate(raw, out var address) && address.Address == raw
                    && address.Host.Contains('.') && !address.Host.EndsWith('.')) ? null : "FieldEmail";
            case "TagsText":
                return raw.Split(',', ';').Any(t => t.Trim().Length > 60) ? "FieldTagLimit" : null;
            case "Category":
                return raw.Length > 60 ? "FieldLimit60" : null;
            case "AgeRating":
                return text is "4+" or "7+" or "12+" or "16+" or "18+" ? null : "FieldAge";
            case "Color":
                return Regex.IsMatch(raw, @"\A#(?:[0-9a-fA-F]{6}|[0-9a-fA-F]{8})\z") ? null : "FieldHex";
            case "Version":
                return text.Length == 0 || Regex.IsMatch(text, @"^[vV]?[0-9]+(?:\.[0-9]+)*(?:[-+][a-zA-Z0-9.+-]+)?$") ? null : "FieldVersion";
            case "DiscountPercent" when text.Length == 0: return null;
            case "DiscountPercent":
                return TryNumber(text, out var discount) && discount is >= 0 and <= 100 ? null : "FieldDiscount";
            case "Rating":
                return TryNumber(text, out var rating) && rating is >= 0 and <= 5 ? null : "FieldRating";
            case "Price": case "SizeMB":
                return TryNumber(text, out var number) && number >= 0 ? null : "FieldNumber";
            default: return null;
        }
    }
}
