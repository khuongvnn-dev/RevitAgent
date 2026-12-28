using RevitAgent.Contracts.Bridge.Mep;

namespace RevitAgent.Tests.Bridge;

/// <summary>A call that names only a family gets the type that the run asks for, and is told when the choice was a guess.</summary>
public sealed class TypeChoiceTests
{
    private const long OneD = 11, OneAndHalfD = 12, TwoD = 13, OtherFamily = 99;

    private static readonly long[] Elbows = [OneD, OneAndHalfD, TwoD];

    private static (int SameSize, int All) Unused(long type) => (0, 0);

    private static (int SameSize, int All) MustNotBeAsked(long type) => throw new InvalidOperationException("reads the model for nothing");

    [Fact]
    public void The_type_that_the_run_asks_for_comes_first_and_the_model_is_not_read_for_it() =>
        Assert.Equal(OneAndHalfD, TypeChoice.Order(Elbows, [OtherFamily, OneAndHalfD], MustNotBeAsked).First());

    [Fact]
    public void Several_types_that_the_run_asks_for_keep_its_order_and_the_others_follow_once() =>
        Assert.Equal([TwoD, OneAndHalfD, OneD], TypeChoice.Order(Elbows, [TwoD, OneAndHalfD, TwoD], Unused));

    [Fact]
    public void Without_a_wish_of_the_run_the_type_used_most_at_this_size_comes_first()
    {
        var uses = new Dictionary<long, (int, int)> { [OneD] = (0, 400), [OneAndHalfD] = (3, 5), [TwoD] = (0, 7) };
        Assert.Equal([OneAndHalfD, OneD, TwoD], TypeChoice.Order(Elbows, [OtherFamily], t => uses[t]));
    }

    [Fact]
    public void Without_any_use_they_stay_as_they_are() => Assert.Equal(Elbows, TypeChoice.Order(Elbows, [], Unused));

    [Fact]
    public void One_type_is_taken_without_reading_the_model() => Assert.Equal([OneD], TypeChoice.Order([OneD], [], MustNotBeAsked));

    [Fact]
    public void A_guess_is_told_with_all_types() =>
        Assert.Equal("'Round Elbow' has the types 1 D, 1.5 D: took 1 D.", TypeChoice.Note("Round Elbow", ["1 D", "1.5 D"], "1 D", routed: false));

    [Fact]
    public void Neither_the_choice_of_the_run_nor_a_single_type_is_told()
    {
        Assert.Null(TypeChoice.Note("Round Elbow", ["1 D", "1.5 D"], "1.5 D", routed: true));
        Assert.Null(TypeChoice.Note("Round Elbow", ["1 D"], "1 D", routed: false));
    }

    [Fact]
    public void A_long_list_is_cut() =>
        Assert.Equal(
            "'Valve' has the types T1, T2, T3, T4, T5, T6, T7, T8, T9, T10 (+2 more): took T12.",
            TypeChoice.Note("Valve", Enumerable.Range(1, 12).Select(i => "T" + i).ToList(), "T12", routed: false));
}
