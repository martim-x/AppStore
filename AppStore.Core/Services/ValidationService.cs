using System;
using System.Globalization;
using System.Linq;
using System.Net.Mail;
using System.Text.RegularExpressions;

namespace Project.Services;

/// <summary>Returns a localization key, or null for a valid field.</summary>
public static class ValidationService
{
    private const NumberStyles FormNumberStyles = NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign;

    public static bool TryPrice(string input, out decimal price) =>
        TryExactDecimal(input, out price) && price is >= 0m and <= 9999999999.99m
            && decimal.Round(price, 2) == price;

    public static bool TryDiscountPercent(string input, out decimal? discount)
    {
        discount = null;
        if (string.IsNullOrWhiteSpace(input)) return true;
        if (!TryExactDecimal(input, out var value) || value is < 0m or > 99m) return false;
        discount = value;
        return true;
    }

    private static bool TryExactDecimal(string input, out decimal value)
    {
        value = 0m;
        var text = input.Trim();
        if (!Regex.IsMatch(text, @"\A[+-]?(?:[0-9]+(?:[.,][0-9]*)?|[.,][0-9]+)\z")) return false;

        var normalized = text.Replace(',', '.');
        var digits = normalized.TrimStart('+', '-').Split('.');
        var whole = digits[0].TrimStart('0');
        var fraction = digits.Length == 2 ? digits[1].TrimEnd('0') : "";
        if (fraction.Length > 28) return false;

        // TryParse can round long inputs. Compare exact decimal digits, ignoring redundant zeroes.
        var magnitude = (whole.Length == 0 ? "0" : whole) + (fraction.Length == 0 ? "" : "." + fraction);
        return decimal.TryParse(normalized, FormNumberStyles, CultureInfo.InvariantCulture, out value)
            && decimal.Abs(value).ToString("0.############################", CultureInfo.InvariantCulture) == magnitude;
    }

    public static System.Collections.Generic.List<string> ParseTags(string? input) =>
        (input ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).ToList();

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
                if (!Regex.IsMatch(raw, @"\A[\p{L}\p{Nd} +#.;-]*\z")) return "FieldTagCharacters";
                return ParseTags(raw).Any(t => t.Length > 60) ? "FieldTagLimit" : null;
            case "Category":
                return raw.Length > 60 ? "FieldLimit60" : null;
            case "AgeRating":
                return text is "4+" or "7+" or "9+" or "12+" or "16+" or "17+" or "18+" ? null : "FieldAge";
            case "Color":
                return Regex.IsMatch(raw, @"\A#(?:[0-9a-fA-F]{6}|[0-9a-fA-F]{8})\z") ? null : "FieldHex";
            case "Version":
                return text.Length == 0 || Regex.IsMatch(text, @"^[vV]?[0-9]+(?:\.[0-9]+)*(?:[-+][a-zA-Z0-9.+-]+)?$") ? null : "FieldVersion";
            case "DiscountPercent":
                return TryDiscountPercent(text, out _) ? null : "FieldDiscount";
            case "Price":
                return TryPrice(text, out _) ? null : "FieldNumber";
            default: return null;
        }
    }
}
