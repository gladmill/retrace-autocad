using Retrace.Core;

namespace Retrace.Tests;

/// <summary>The rules for the `picks` of a distance or angle result: which inner results count, when the list is cleared, mouse or keys.</summary>
public class DistancePicksTests
{
    static readonly double[] P1 = [1, 2, 0], P2 = [3, 4, 0];
    static readonly string[] Inside = ["distance", "point"];

    static string By(Dictionary<string, object?> d) => (string)d["by"]!;

    [Fact]
    public void Points_of_a_distance_prompt_count_in_order_with_how_each_was_given()
    {
        var n = new DistancePicks();
        Assert.True(n.NotePoint("point", Inside, P1, freshInput: true, click: true));
        Assert.True(n.NotePoint("point", Inside, P2, freshInput: true, click: false));
        var r = n.Result("distance", ok: true)!;
        Assert.Equal(2, r.Count);
        Assert.Equal(new[] { "mouse", "keys" }, r.Select(By));
        Assert.Equal(P2, (double[])r[1]["pt"]!);
    }

    [Fact]
    public void A_point_with_no_input_behind_it_is_noise_and_does_not_count()
    {
        var n = new DistancePicks();
        Assert.False(n.NotePoint("point", Inside, P1, freshInput: false, click: false));
        Assert.Equal(0, n.Count);
        Assert.Empty(n.Result("distance", ok: true)!);
    }

    [Theory]
    [InlineData(5, 3, 2, 1000, 900, true)]    // a new input, recent
    [InlineData(5, 5, 2, 1000, 900, false)]   // a prompt result already claimed it
    [InlineData(5, 3, 5, 1000, 900, false)]   // an earlier point of this prompt used it
    [InlineData(5, 3, 2, 1600, 900, false)]   // nothing pressed within 500 ms
    [InlineData(5, 3, 2, 1400, 900, true)]    // exactly on the window
    public void Input_evidence_is_the_one_ClaimInput_uses_without_claiming(long input, long claimed, long used, long now, long lastInput, bool fresh)
        => Assert.Equal(fresh, InputEvidence.IsFresh(input, claimed, used, now, lastInput));

    [Fact]
    public void A_number_typed_gives_an_empty_list_not_null()
    {
        var n = new DistancePicks();
        var r = n.Result("distance", ok: true);
        Assert.NotNull(r);
        Assert.Empty(r!);
    }

    [Theory]
    [InlineData("point", "distance", "point")]
    [InlineData("corner", "angle", "corner")]
    public void Only_a_point_or_corner_directly_inside_a_distance_or_angle_prompt_counts(string kind, string outer, string inner)
    {
        var n = new DistancePicks();
        Assert.True(n.NotePoint(kind, [outer, inner], P1, true, true));
        Assert.False(n.NotePoint("point", ["corner", "point"], P2, true, true));        // GetCorner's inner point
        Assert.False(n.NotePoint("point", ["selection", "point"], P2, true, true));     // a click of a selection
        Assert.False(n.NotePoint("point", ["point"], P2, true, true));                  // a plain point prompt
        Assert.False(n.NotePoint("distance", ["distance"], P2, true, true));            // not a point result
        Assert.False(n.NotePoint("point", Inside, null, true, true));                   // no point value
        Assert.Equal(1, n.Count);
    }

    [Fact]
    public void The_result_is_only_for_an_OK_distance_or_angle_and_the_list_is_cleared_either_way()
    {
        var n = new DistancePicks();
        n.NotePoint("point", Inside, P1, true, true);
        Assert.Null(n.Result("distance", ok: false));   // Esc after one point
        Assert.Equal(0, n.Count);
        n.NotePoint("point", Inside, P1, true, true);
        Assert.Null(n.Result("double", ok: true));
        Assert.Equal(0, n.Count);
        n.NotePoint("point", ["angle", "point"], P1, true, true);
        Assert.Single(n.Result("angle", ok: true)!);
    }

    [Fact]
    public void A_nested_distance_prompt_does_not_leave_its_points_for_the_enclosing_result()
    {
        var n = new DistancePicks();
        n.NotePoint("point", ["selection", "distance", "point"], P1, true, true);
        n.NestedEnded("distance");
        Assert.Equal(0, n.Count);
        n.NotePoint("point", ["distance", "point"], P2, true, true);
        n.NestedEnded("point");   // a nested point prompt ending leaves the list alone
        Assert.Equal(1, n.Count);
    }

    [Fact]
    public void A_new_outermost_prompt_starts_empty()
    {
        var n = new DistancePicks();
        n.NotePoint("point", Inside, P1, true, true);
        n.OutermostPromptStarted();
        Assert.Empty(n.Result("distance", ok: true)!);
    }
}
