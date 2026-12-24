using RMS.Libraries.Compensation;
using RMS.Libraries.Offers;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Shared;
using RMS.Libraries.Verification;

namespace RMS.Tests;

/// <summary>Salary and letter rules without a database.</summary>
public sealed class OfferRuleTests
{
    private static SalaryComponent C(string code, string calculation, decimal? rate = null) => new() { Code = code, Name = code, Kind = "Earning", Calculation = calculation, Rate = rate };
    private static readonly SalaryComponent[] Standard = [C("BASIC", "CtcPercent", 50), C("HRA", "BasicPercent", 40), C("SPECIAL", "Balance"), C("GRATUITY", "BasicPercent", 4.81m), C("VARIABLE", "Manual")];

    [Theory]
    [InlineData(1_000_000)]
    [InlineData(999_999)]
    [InlineData(1)]
    [InlineData(733_333.33)]
    public void The_breakdown_always_adds_up_to_the_ctc(decimal ctc)
    {
        var amounts = SalaryRules.Split(ctc, Standard, new Dictionary<string, decimal>());
        Assert.Equal(ctc, amounts.Values.Sum());
        Assert.All(amounts.Values, a => Assert.True(a >= 0));
    }

    [Fact]
    public void Amounts_by_hand_are_kept_and_reduce_the_balance()
    {
        var amounts = SalaryRules.Split(1_000_000, Standard, new Dictionary<string, decimal> { ["VARIABLE"] = 100_000, ["SPECIAL"] = 5 });
        Assert.Equal((500_000m, 200_000m, 24_050m, 100_000m, 175_950m), (amounts["BASIC"], amounts["HRA"], amounts["GRATUITY"], amounts["VARIABLE"], amounts["SPECIAL"]));
    }

    [Fact]
    public void Rules_that_cannot_work_are_explained()
    {
        Assert.Contains("more than the CTC", Assert.Throws<BusinessRuleException>(() => SalaryRules.Split(100, Standard, new Dictionary<string, decimal> { ["VARIABLE"] = 90 })).Message);
        Assert.Contains("Only one", Assert.Throws<BusinessRuleException>(() => SalaryRules.Split(100, [C("A", "Balance"), C("B", "Balance")], new Dictionary<string, decimal>())).Message);
        Assert.Contains("BASIC", Assert.Throws<BusinessRuleException>(() => SalaryRules.Split(100, [C("HRA", "BasicPercent", 40)], new Dictionary<string, decimal>())).Message);
    }

    [Theory]
    [InlineData(1000, 0, 1001, 0, true)]
    [InlineData(1000, 0, 1000, 0, false)]
    [InlineData(1000, 0, 900, 0, false)]
    [InlineData(1000, 50, 1000, 51, true)]
    [InlineData(1000, 50, 900, 60, true)] // Less salary does not pay for a higher buyout.
    [InlineData(1000, 50, 1000, 0, false)]
    public void Any_increase_needs_approval_again(decimal ctc, decimal buyout, decimal newCtc, decimal newBuyout, bool expected)
    {
        Assert.Equal(expected, SalaryRules.NeedsApproval((ctc, buyout == 0 ? null : buyout), newCtc, newBuyout == 0 ? null : newBuyout));
        Assert.True(SalaryRules.NeedsApproval(null, newCtc, null));
    }

    [Fact]
    public void Percentages_are_missing_without_a_base()
    {
        Assert.Equal((110m, 25m), (SalaryRules.PercentOf(110, 100), SalaryRules.IncreasePercent(125, 100)));
        Assert.Null(SalaryRules.PercentOf(1, null));
        Assert.Null(SalaryRules.IncreasePercent(1, 0));
    }

    [Theory]
    [InlineData("CtcPercent", null, "rate")]
    [InlineData("Balance", "10", "rate")]
    [InlineData("Balance", null, null)]
    [InlineData("BasicPercent", "40", null)]
    public void A_component_has_a_percentage_only_when_it_uses_one(string calculation, string? rate, string? field) =>
        Assert.Equal(field, SalaryComponentNames.Check("X", new Dictionary<string, string?> { ["calculation"] = calculation, ["rate"] = rate })?.Item1);

    // ---------------------------------------------------------------- letters
    private const string Good = "Dear {{CandidateName}},\n\nWe offer {{ Designation }} at {{AnnualCtc}} from {{JoiningDate}}.\n\n{{SalaryTable}}";

    [Fact]
    public void A_template_with_a_mistake_is_refused()
    {
        Assert.Null(LetterText.Problem(Good, "Offer"));
        Assert.Contains("CandidatName", LetterText.Problem(Good + " {{CandidatName}}", "LOI"));
        Assert.Contains("not closed", LetterText.Problem(Good + " {{Company", "LOI"));
        Assert.Contains("JoiningDate", LetterText.Problem(Good.Replace("{{JoiningDate}}", "soon"), "LOI"));
        Assert.Contains("SalaryTable", LetterText.Problem(Good.Replace("{{SalaryTable}}", ""), "Offer"));
        Assert.Contains("own", LetterText.Problem(Good + "\nSee {{SalaryTable}} here", "Offer"));
    }

    [Fact]
    public void A_letter_is_filled_and_never_filled_twice()
    {
        var data = LetterData.Sample("RTL", "Rosmerta", new DateOnly(2026, 12, 23));
        data.CandidateName = "{{AnnualCtc}}"; // A name is text, whatever it contains.
        var text = LetterText.Fill(Good, data);
        Assert.StartsWith("Dear {{AnnualCtc}},", text);
        Assert.Contains("Senior Engineer at", text);
        Assert.Contains("06 February 2027", text);
        Assert.Contains(LetterText.SalaryTable, text);
        data.BuyoutAmount = null;
        Assert.DoesNotContain("buyout", LetterText.Fill("{{NoticeBuyout}}", data));
    }

    [Theory]
    [InlineData(1_250_000, "Rupees twelve lakh fifty thousand only")]
    [InlineData(10_000_001, "Rupees one crore one only")]
    [InlineData(45_099, "Rupees forty-five thousand ninety-nine only")]
    [InlineData(100.5, "Rupees one hundred and fifty paise only")]
    public void Amounts_are_written_the_indian_way(decimal amount, string words) => Assert.Equal(words, LetterText.InWords(amount));

    [Fact]
    public void A_discrepancy_is_not_told_to_people_without_access()
    {
        Assert.Equal(VerificationStatus.Public("Clear"), VerificationStatus.Public("Discrepancy"));
        Assert.Equal(VerificationStatus.Public("Clear"), VerificationStatus.Public("Exception"));
    }
}