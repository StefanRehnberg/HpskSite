using HpskSite.Models;
using HpskSite.Services;
using Microsoft.AspNetCore.Mvc;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;

namespace HpskSite.Controllers
{
    /// <summary>
    /// Fas B5: innehållet i träningspanelen — dialogen som öppnas när en medlem klickar på en
    /// träning i kalendern, på klubbsidan eller i flödet (Stefans beslut 2026-10-04: panel, ingen
    /// egen sida).
    ///
    /// <para>Panelen är en IFRAME i dialogen, och det här är sidan i den. Skälet är
    /// anmälningskortet: det finns i ett exemplar per sida och läser sitt tillfälle vid
    /// sidladdning, med betalningsdialog och lånevapen. Att rendera det i en iframe ger exakt samma
    /// kort som en händelse har, i stället för en andra, glidande kopia skriven för en dialog.</para>
    ///
    /// <para>Routad, ingen Umbraco-nod. Ingen inloggning krävs för att SE träningen — kortet säger
    /// själv vad en utloggad behöver göra.</para>
    /// </summary>
    [Route("traning/panel")]
    public class TrainingPanelController : Controller
    {
        private readonly ClubEventParticipationService _participation;
        private readonly IMemberManager _memberManager;
        private readonly IMemberService _memberService;
        private readonly HpskSite.Services.Training.TrainingCourseService _courses;
        private readonly TrainingGroupService _groups;
        private readonly RangeCalendarService _rangeCalendar;

        public TrainingPanelController(
            ClubEventParticipationService participation,
            IMemberManager memberManager,
            IMemberService memberService,
            HpskSite.Services.Training.TrainingCourseService courses,
            TrainingGroupService groups,
            RangeCalendarService rangeCalendar)
        {
            _rangeCalendar = rangeCalendar;
            _courses = courses;
            _groups = groups;
            _participation = participation;
            _memberManager = memberManager;
            _memberService = memberService;
        }

        [HttpGet("")]
        public async Task<IActionResult> Index(int id = 0)
        {
            var model = new TrainingPanelModel { Id = id };
            var ctx = _participation.GetTrainingContext(id);
            if (ctx == null)
            {
                model.Error = "Träningen finns inte längre.";
                return View("~/Views/TrainingPanel.cshtml", model);
            }

            model.Name = ctx.EventName;
            model.Date = ctx.EventDate;
            model.EndDate = ctx.EventEndDate;
            model.Venue = ctx.Venue;
            model.ClubName = ctx.OwnerName;
            model.IsCancelled = ctx.IsCancelled;
            model.IsMandatory = ctx.IsMandatory;
            model.RegistrationRequired = ctx.RegistrationRequired;
            model.LoanWeaponsOffered = ctx.LoanWeaponsOffered;
            if (ctx.SkjutledareMemberId is > 0)
                model.SkjutledareName = _memberService.GetById(ctx.SkjutledareMemberId.Value)?.Name ?? "";

            var t = _participation.GetTrainingRow(id);
            model.Discipline = ActivityDiscipline.Label(t?.Discipline);
            model.Description = t?.Description ?? "";
            if (t?.RangeId is > 0)
            {
                var (range, sections) = _rangeCalendar.GetRangeWithSections(t.RangeId.Value);
                if (range != null)
                {
                    model.RangeId = range.Id;
                    model.RangeName = range.Name;
                    var mine = _rangeCalendar.SectionIdsFor(HpskSite.Models.RangeCalendarKind.Training, new[] { id }).GetValueOrDefault(id) ?? new List<int>();
                    model.RangeSectionLabel = string.Join(", ", sections.Where(s => mine.Contains(s.Id)).Select(s => s.Label));
                }
            }

            var current = await _memberManager.GetCurrentMemberAsync();
            var me = current?.Email == null ? null : _memberService.GetByEmail(current.Email);
            model.CanManage = me != null && await _participation.CanManageAsync(ctx, me.Id);
            if (me != null)
            {
                model.MyCourses = _courses.CoursesForMemberOnTraining(me.Id, id);
                // Kurser den inloggade får leda (instruktör, klubbadmin, skjutledare) som tillfället hör
                // till: deras Upprop är rätt ställe för närvaron, inte träningens allmänna lista.
                foreach (var c in _courses.CoursesOnTraining(id))
                    if (await _groups.CanManageTrainingGroup(c.GroupId)) model.LedCourses.Add(c);
            }
            return View("~/Views/TrainingPanel.cshtml", model);
        }
    }

    public class TrainingPanelModel
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public DateTime? Date { get; set; }
        public DateTime? EndDate { get; set; }
        public string Venue { get; set; } = "";
        public int RangeId { get; set; }
        public string RangeName { get; set; } = "";
        public string RangeSectionLabel { get; set; } = "";
        public string ClubName { get; set; } = "";
        public string Discipline { get; set; } = "";
        public string Description { get; set; } = "";
        public string SkjutledareName { get; set; } = "";
        public bool IsCancelled { get; set; }
        public bool IsMandatory { get; set; }
        public bool RegistrationRequired { get; set; }
        /// <summary>Erbjuds lånevapen visar anmälningskortet självt att man inte behöver anmäla sig, med bokningen under.</summary>
        public bool LoanWeaponsOffered { get; set; }
        public bool CanManage { get; set; }
        /// <summary>Kurserna den inloggade går som tillfället hör till, med kursens krav.</summary>
        public List<HpskSite.Services.Training.TrainingCourseService.MemberCourseOnTraining> MyCourses { get; set; } = new();
        /// <summary>Kurser den inloggade får leda som tillfället hör till.</summary>
        public List<HpskSite.Services.Training.TrainingCourseService.CourseOnTraining> LedCourses { get; set; } = new();
        public string? Error { get; set; }
    }
}
