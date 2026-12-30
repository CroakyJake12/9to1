namespace Haven.UI;

public static class ConversationTypography
{
    public const double BodySize = 14;
    public const int BodyWeight = 500;

    public static (double Size, int Weight) Heading(int level) => level switch
    {
        1 => (22, 750), 2 => (20, 700), 3 => (18, 700),
        4 => (16, 700), 5 => (15, 650), _ => (14, 650)
    };
}
