namespace Haven.UI;

public static class ConversationTypography
{
    public const double BodySize = 16;
    public const int BodyWeight = 600;

    public static (double Size, int Weight) Heading(int level) => level switch
    {
        1 => (29, 800), 2 => (24, 750), 3 => (21, 700),
        4 => (19, 700), 5 => (17, 700), _ => (16, 700)
    };
}
