public static class RuntimeSessionData
{
    public static SessionData Session { get; private set; }
    public static string Pin { get; private set; }

    public static string PresentationTitle { get; private set; }
    public static string PresentationPurpose { get; private set; }
    public static int DurationSeconds { get; private set; }
    public static double DurationMinutes => DurationSeconds / 60d;
    public static string DurationLabel => DurationSeconds % 60 == 0 ? $"{DurationSeconds / 60}분" : $"{DurationSeconds / 60}분 {DurationSeconds % 60}초";
    public static string EnvironmentType { get; private set; }
    public static int QaCount { get; private set; }
    public static string UsedLanguage { get; private set; }

    public static string PresentationScript { get; private set; }
    public static string[] SlideImageUrls { get; private set; }

    public static string AudienceExpertise { get; private set; }
    public static string AudienceInterest { get; private set; }
    public static int AudienceScale { get; private set; }
    public static string AudienceType { get; private set; }

    public static bool IsLoaded =>
        !string.IsNullOrWhiteSpace(Pin);

    public static void Load(
        string pin,
        SessionData session)
    {
        Session = session;
        Pin = pin;

        Page1 page1 = session?.page_1;
        Page2 page2 = session?.page_2;
        Page3 page3 = session?.page_3;

        PresentationTitle =
            page1?.presentation_title ?? "";

        PresentationPurpose =
            page1?.presentation_purpose ?? "";

        DurationSeconds = Rehear.Evc.Data.PresentationTiming.ResolveSeconds(page1?.duration_minutes ?? 0, page1?.duration_seconds ?? 0);

        EnvironmentType =
            page1?.environment_type ?? "";

        QaCount =
            page1?.qa_count ?? 0;

        UsedLanguage =
            page1?.used_language ?? "ko";
        RehearUiLocalization.SetLanguage(string.IsNullOrWhiteSpace(page1?.ui_language)
            ? RehearUiLocalization.Language : page1.ui_language);

        PresentationScript =
            page2?.presentation_script_content ?? "";

        SlideImageUrls =
            page2?.slide_image?.image_urls;

        AudienceExpertise =
            page3?.audience_expertise ?? "";

        AudienceInterest =
            page3?.audience_interest ?? "";

        AudienceScale =
            NormalizeAudienceScale(page3?.audience_scale ?? 6);

        AudienceType =
            page3?.audience_type ?? "";
    }

    internal static bool IsValidAudienceScale(int count) =>
        count >= ConferenceSeatLayout.MinimumSeats && count <= ConferenceSeatLayout.MaximumSeats;

    internal static int NormalizeAudienceScale(int count)
    {
        if (!IsValidAudienceScale(count))
            throw new System.ArgumentOutOfRangeException(nameof(count), "청중 규모는 4~10명이어야 합니다.");
        return count;
    }

    public static void Clear()
    {
        Rehear.Evc.Presentation.AudienceExperiment.Clear();
        Session = null;
        Pin = "";

        PresentationTitle = "";
        PresentationPurpose = "";
        DurationSeconds = 0;
        EnvironmentType = "";
        QaCount = 0;
        UsedLanguage = "";

        PresentationScript = "";
        SlideImageUrls = null;

        AudienceExpertise = "";
        AudienceInterest = "";
        AudienceScale = 0;
        AudienceType = "";
    }
}
