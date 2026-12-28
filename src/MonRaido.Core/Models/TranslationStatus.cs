namespace MonRaido.Core.Models;

public enum TranslationStatus
{
    Untranslated = 0,
    MachineTranslated = 1,
    NeedsReview = 2,
    Approved = 3,
    Ignored = 4
}
