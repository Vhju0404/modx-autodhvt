using System;
using System.Text;

public static class TextInputEditor
{
    public static bool Insert(string current, int caret, string committed, int inputType,
        int maxLength, out string updated, out int updatedCaret)
    {
        updated = current;
        updatedCaret = caret;
        if (string.IsNullOrEmpty(committed) || caret < 0 || caret > current.Length)
            return false;

        StringBuilder accepted = new StringBuilder(committed.Length);
        foreach (Rune rune in committed.EnumerateRunes())
        {
            if (Rune.IsControl(rune)) continue;
            int scalar = rune.Value;
            if (inputType == TField.INPUT_TYPE_NUMERIC && (scalar < '0' || scalar > '9')) continue;
            if (inputType == TField.INPUT_ALPHA_NUMBER_ONLY &&
                !((scalar >= '0' && scalar <= '9') || (scalar >= 'A' && scalar <= 'Z') || (scalar >= 'a' && scalar <= 'z'))) continue;
            if (current.Length + accepted.Length + rune.Utf16SequenceLength > maxLength) break;
            accepted.Append(rune.ToString());
        }
        if (accepted.Length == 0) return false;

        string prefix = current.Substring(0, caret) + accepted.ToString();
        updated = (prefix + current.Substring(caret)).Normalize(NormalizationForm.FormC);
        updatedCaret = prefix.Normalize(NormalizationForm.FormC).Length;
        return true;
    }
}
