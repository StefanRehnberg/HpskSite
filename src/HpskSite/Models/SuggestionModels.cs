using HpskSite.Services.Suggestions;

namespace HpskSite.Models
{
    /// <summary>
    /// Ett förslag som vyn visar. <b>Bär aldrig en medlems id, e-post eller något namn som tittaren inte ska se:</b> servern avgör namnet (<see cref="SuggestionRules.ProposerName"/>) innan modellen byggs.
    /// Ett spärrtest (SuggestionTests) fäller bygget om en egenskap här heter MemberId, Email eller liknande.
    /// </summary>
    public sealed class SuggestionCardModel
    {
        public int Id { get; init; }
        public string Title { get; init; } = "";
        public string Body { get; init; } = "";
        public string Status { get; init; } = SuggestionRules.New;
        public string StatusLabel => SuggestionRules.Label(Status);
        /// <summary>"Anna S.", "Utan namn" eller "Tidigare medlem" — aldrig ett namn som tittaren inte får se.</summary>
        public string AuthorLabel { get; init; } = "";
        /// <summary>Sant när författaren ser sitt eget namn på ett förslag som andra ser utan namn (och administratören): då visas en rad som förklarar det.</summary>
        public bool NameHiddenFromOthers { get; init; }
        public DateTime CreatedDate { get; init; }
        public DateTime? EditedDate { get; init; }
        public int VoteCount { get; init; }
        public int CommentCount { get; init; }
        public bool MyVote { get; init; }
        public bool HasUnread { get; init; }
        public bool IsMine { get; init; }
        public bool Hidden { get; init; }
        public int OpenReports { get; init; }
        public bool CanVote { get; init; }
        public bool CanComment { get; init; }
        public bool CanEdit { get; init; }
        /// <summary>Författaren får ta bort sitt eget förslag (raderas helt om ingen annan engagerat sig, annars döljs det).</summary>
        public bool CanDelete { get; init; }
        /// <summary>Har någon annan röstat eller kommenterat? Styr texten vid borttagning (radera eller dölja).</summary>
        public bool HasOtherActivity { get; init; }
        public string Url => "/forslag/" + Id;
    }

    public sealed class SuggestionListModel
    {
        public List<SuggestionCardModel> Cards { get; init; } = new();
        public int Total { get; init; }
        public int TotalVisible { get; init; }
        public int Page { get; init; } = 1;
        public int PageCount { get; init; } = 1;
        public string? Status { get; init; }
        public string Query { get; init; } = "";
        public string Sort { get; init; } = "top";
        public bool OnlyMine { get; init; }
        public bool Admin { get; init; }
        public int Unread { get; init; }
    }

    public sealed class SuggestionEventModel
    {
        public string Kind { get; init; } = "";
        public string Text { get; init; } = "";
        public string? Note { get; init; }
        public DateTime CreatedDate { get; init; }
        public int? RelatedId { get; init; }
    }

    public sealed class SuggestionCommentModel
    {
        public int Id { get; init; }
        public string Display { get; init; } = "";
        public string Initials { get; init; } = "?";
        public bool HiddenFromOthers { get; init; }
        public string Body { get; init; } = "";
        public DateTime CreatedDate { get; init; }
        public DateTime? EditedDate { get; init; }
        public bool IsDeleted { get; init; }
        public bool IsMine { get; init; }
        public bool CanEdit { get; init; }
        public bool CanDelete { get; init; }
        public bool CanReport { get; init; }
        public bool CanRestore { get; init; }
        public int OpenReports { get; init; }
    }

    public sealed class SuggestionCommentsModel
    {
        public int SuggestionId { get; init; }
        public bool CanComment { get; init; }
        public bool Admin { get; init; }
        public string? ClosedReason { get; init; }
        public int Total { get; init; }
        public List<SuggestionCommentModel> Rows { get; init; } = new();
    }

    public sealed class SuggestionDetailModel
    {
        public SuggestionCardModel Card { get; init; } = new();
        public List<SuggestionEventModel> Events { get; init; } = new();
        public SuggestionCommentsModel Comments { get; init; } = new();
        public bool Admin { get; init; }
        public bool CanReport { get; init; }
        /// <summary>Bara för sajtadministratören: vilka som röstat (namn), och vilka förslag man kan slå ihop med.</summary>
        public List<string> VoterNames { get; init; } = new();
        public int GoneVoters { get; init; }
        public List<(int Id, string Title)> MergeTargets { get; init; } = new();
    }

    /// <summary>Vad sidan visar när tittaren är inloggad men inte får använda den än: under 18 eller en ålder som inte går att fastställa.</summary>
    public sealed class SuggestionLockedModel
    {
        public bool Minor { get; init; }
    }
}
