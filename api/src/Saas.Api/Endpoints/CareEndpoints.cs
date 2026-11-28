using Microsoft.AspNetCore.Mvc;
using Saas.Api.Infrastructure;
using Saas.Application.Common;
using Saas.Application.Care;
using Saas.Domain.Care;

namespace Saas.Api.Endpoints;

/// <summary>CareLink: the clinic's own area. Staff roles are the shared team roles plus a clinical role; later tasks add their routes to this group.</summary>
public static class CareEndpoints
{
    public static void MapCareEndpoints(this IEndpointRouteBuilder app)
    {
        var care = app.MapGroup("/api/care").RequireAuthorization(Policies.CareProduct).WithTags("Care");

        // The emergency-access reason travels only in the X-Care-Reason header: a ?reason= query is refused, so a client that sends it
        // learns at once instead of leaking reasons into URLs and request logs.
        care.AddEndpointFilter((context, next) =>
        {
            if (context.HttpContext.Request.Query.ContainsKey("reason"))
                throw BadRequestException.Field("reason", $"Send the reason in the {RecordGuard.ReasonHeader} header, not the address.");
            return next(context);
        });

        // Owner and Admin manage settings and staff; the services check again through CareAccess.
        const string leadership = Policies.Admin;

        care.MapGet("/setup", (CareSetupService s, CancellationToken ct) => s.GetAsync(ct));
        care.MapPut("/settings/profile", (SaveClinicProfileRequest r, CareSetupService s, CancellationToken ct) => s.SaveProfileAsync(r, ct))
            .RequireAuthorization(leadership);

        // Wave 1: the clinic logo (leadership writes; every member reads it for the letterhead and the app) and each member's own signature
        // (printed on their prescriptions, discharge summaries and receipts). Private images, resized and re-encoded on upload, read only here.
        care.MapPut("/settings/logo", (IFormFile file, CareBrandingService s, CancellationToken ct) => s.UploadLogoAsync(file.ToUpload(), ct))
            .RequireAuthorization(leadership).DisableAntiforgery();
        care.MapDelete("/settings/logo", async (CareBrandingService s, CancellationToken ct) =>
        {
            await s.DeleteLogoAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(leadership);
        care.MapGet("/settings/logo", async (CareBrandingService s, HttpContext http, CancellationToken ct) =>
        {
            var image = await s.LogoAsync(ct);
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(image.Content, image.ContentType);
        });
        care.MapPut("/staff/me/signature", (IFormFile file, CareBrandingService s, CancellationToken ct) => s.UploadSignatureAsync(file.ToUpload(), ct))
            .DisableAntiforgery();
        care.MapDelete("/staff/me/signature", async (CareBrandingService s, CancellationToken ct) =>
        {
            await s.DeleteSignatureAsync(ct);
            return Results.NoContent();
        });
        care.MapGet("/staff/me/signature", async (CareBrandingService s, HttpContext http, CancellationToken ct) =>
        {
            var image = await s.SignatureAsync(ct);
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(image.Content, image.ContentType);
        });

        care.MapGet("/staff", (CareStaffService s, CancellationToken ct) => s.ListAsync(ct)).RequireAuthorization(leadership);
        care.MapGet("/staff/me", (CareStaffService s, CancellationToken ct) => s.MeAsync(ct));
        care.MapPut("/staff/{userId:guid}", (Guid userId, SaveCareStaffRequest r, CareStaffService s, CancellationToken ct) => s.UpdateAsync(userId, r, ct))
            .RequireAuthorization(leadership);

        // Price list: everyone reads; leadership or the cashier writes (checked in the service).
        care.MapGet("/price-list", (bool? active, PriceCategory? category, PriceListService s, CancellationToken ct) => s.ListAsync(active, category, ct));
        care.MapPost("/price-list", (SavePriceItemRequest r, PriceListService s, CancellationToken ct) => s.CreateAsync(r, ct));
        care.MapPut("/price-list/{id:guid}", (Guid id, SavePriceItemRequest r, PriceListService s, CancellationToken ct) => s.UpdateAsync(id, r, ct));

        // Patients: everyone searches and reads demographics; front desk and above register and edit; clinical facts are clinical only.
        // There is deliberately no DELETE: a patient is made inactive instead.
        care.MapGet("/patients", (string? q, PatientService s, CancellationToken ct) => s.SearchAsync(q, ct));
        care.MapPost("/patients", (SavePatientRequest r, PatientService s, CancellationToken ct) => s.RegisterAsync(r, ct));
        // Wave 1: the registration form's duplicate check before saving (front desk and above; names in the body, not the address).
        care.MapPost("/patients/duplicates", (DuplicateCheckRequest r, PatientService s, CancellationToken ct) => s.DuplicatesAsync(r, ct));
        // A clinical caller opens the record through RecordGuard (logged); the X-Care-Reason header carries the emergency-access reason
        // when there's no care relationship. The access log is the medical director's only.
        care.MapGet("/patients/{id:guid}", (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, PatientService s, CancellationToken ct) =>
            s.GetAsync(id, reason, ct));
        care.MapGet("/patients/{id:guid}/access-log", (Guid id, RecordGuard g, CancellationToken ct) => g.LogAsync(id, ct))
            .RequireAuthorization(Policies.Owner);
        care.MapPut("/patients/{id:guid}", (Guid id, SavePatientRequest r, PatientService s, CancellationToken ct) => s.UpdateAsync(id, r, ct));
        care.MapPut("/patients/{id:guid}/clinical-facts", (Guid id, SaveClinicalFactsRequest r, PatientService s, CancellationToken ct) =>
            s.SaveClinicalFactsAsync(id, r, ct));
        care.MapPost("/patients/{id:guid}/inactive", (Guid id, PatientService s, CancellationToken ct) => s.SetInactiveAsync(id, true, ct));
        care.MapPost("/patients/{id:guid}/active", (Guid id, PatientService s, CancellationToken ct) => s.SetInactiveAsync(id, false, ct));
        // Patient portal (Task 15): front desk and leadership invite (a single-use 14-day link, emailed and offered as WhatsApp) and see or
        // revoke the portal accounts linked to the patient.
        care.MapPost("/patients/{id:guid}/invites", (Guid id, PatientInviteRequest r, PatientInviteService s, CancellationToken ct) => s.InviteAsync(id, r, ct));
        care.MapGet("/patients/{id:guid}/invites", (Guid id, PatientInviteService s, CancellationToken ct) => s.PendingAsync(id, ct));
        care.MapPost("/patients/{id:guid}/invites/{inviteId:guid}/cancel", async (Guid id, Guid inviteId, PatientInviteService s, CancellationToken ct) =>
        {
            await s.CancelInviteAsync(id, inviteId, ct);
            return Results.NoContent();
        });
        care.MapGet("/patients/{id:guid}/portal-links", (Guid id, PatientInviteService s, CancellationToken ct) => s.LinksAsync(id, ct));
        care.MapDelete("/patients/{id:guid}/portal-links/{linkId:guid}", async (Guid id, Guid linkId, PatientInviteService s, CancellationToken ct) =>
        {
            await s.RevokeAsync(id, linkId, ct);
            return Results.NoContent();
        });

        // Doctors, schedules and appointments. Hours are Lagos wall-clock times; slots and appointments travel as UTC instants. The schedule is
        // leadership's or that doctor's; slots, the doctor list and appointments are front desk and above (the cashier gets 403).
        care.MapGet("/doctors", (AppointmentService s, CancellationToken ct) => s.DoctorsAsync(ct));
        care.MapGet("/doctors/{userId:guid}/schedule", (Guid userId, AppointmentService s, CancellationToken ct) => s.GetScheduleAsync(userId, ct));
        care.MapPut("/doctors/{userId:guid}/schedule", (Guid userId, SaveScheduleRequest r, AppointmentService s, CancellationToken ct) =>
            s.SaveScheduleAsync(userId, r, ct));
        care.MapGet("/doctors/{userId:guid}/slots", (Guid userId, DateOnly? date, AppointmentService s, CancellationToken ct) =>
            s.SlotsForDeskAsync(userId, date, ct));
        care.MapGet("/appointments", (DateOnly? date, Guid? doctorUserId, Guid? patientId, AppointmentStatus? status, AppointmentService s, CancellationToken ct) =>
            s.ListAsync(date, doctorUserId, patientId, status, ct));
        care.MapPost("/appointments", (BookRequest r, AppointmentService s, CancellationToken ct) => s.BookForDeskAsync(r, ct));
        care.MapPut("/appointments/{id:guid}", (Guid id, RescheduleRequest r, AppointmentService s, CancellationToken ct) => s.RescheduleAsync(id, r, ct));
        care.MapPost("/appointments/{id:guid}/cancel", (Guid id, AppointmentService s, CancellationToken ct) => s.CancelAsync(id, ct));

        // Visits and the queue: front desk and above check in; everyone reads the queue and a visit (demographics, stage, urgency, wait);
        // vital signs are clinical (triage by doctors and nurses; reads through RecordGuard, with the X-Care-Reason header for emergencies).
        care.MapPost("/visits", (CheckInRequest r, VisitService s, CancellationToken ct) => s.CheckInAsync(r, ct));
        care.MapGet("/queue", (DateOnly? date, bool? mine, VisitService s, CancellationToken ct) => s.QueueAsync(date, mine, ct));
        care.MapGet("/visits/{id:guid}", (Guid id, VisitService s, CancellationToken ct) => s.GetAsync(id, ct));
        care.MapGet("/visits/{id:guid}/vitals", (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, VisitService s, CancellationToken ct) =>
            s.VitalsAsync(id, reason, ct));
        care.MapPost("/visits/{id:guid}/triage", (Guid id, TriageRequest r, VisitService s, CancellationToken ct) => s.TriageAsync(id, r, ct));
        care.MapPost("/visits/{id:guid}/stage", (Guid id, StageRequest r, VisitService s, CancellationToken ct) => s.SetStageAsync(id, r, ct));

        // Consultations: the visit's doctor (or the medical director) opens one per visit through RecordGuard; only the author saves or
        // signs the draft; a signed note is final and any clinical staff member adds addenda (X-Care-Reason header for emergency access).
        care.MapPost("/visits/{id:guid}/consultation", (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, ConsultationService s, CancellationToken ct) =>
            s.OpenAsync(id, reason, ct));
        care.MapPut("/consultations/{id:guid}", (Guid id, SaveConsultationRequest r, ConsultationService s, CancellationToken ct) => s.SaveAsync(id, r, ct));
        care.MapPost("/consultations/{id:guid}/sign", (Guid id, ConsultationService s, CancellationToken ct) => s.SignAsync(id, ct));
        care.MapPost("/notes/{kind}/{id:guid}/addenda", (string kind, Guid id, AddAddendumRequest r, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason,
            ConsultationService s, CancellationToken ct) => s.AddAddendumAsync(kind, id, r, reason, ct));
        care.MapGet("/diagnosis-codes", (string? q, ConsultationService s, CancellationToken ct) => s.CodesAsync(q, ct));
        // The patient record timeline: clinical only, through RecordGuard (area record).
        care.MapGet("/patients/{id:guid}/record", (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, RecordTimelineService s, CancellationToken ct) =>
            s.GetAsync(id, reason, ct));

        // Prescriptions and tests: doctors prescribe and request from their own visit's consultation (writes, not logged opens); an allergy
        // match needs allergyAcknowledged. Doctors and nurses record results (text and/or a file, JSON or multipart). The PDF and the
        // result file's signed link are clinical reads through RecordGuard (X-Care-Reason header for emergency access).
        care.MapPost("/prescriptions", (CreatePrescriptionRequest r, PrescriptionService s, CancellationToken ct) => s.CreateAsync(r, ct));
        care.MapGet("/prescriptions/{id:guid}/pdf", async (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, PrescriptionService s,
            HttpContext http, CancellationToken ct) =>
        {
            var (pdf, name) = await s.PdfAsync(id, reason, ct);
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(pdf, "application/pdf", name);
        });
        care.MapPost("/tests", (CreateTestRequest r, TestService s, CancellationToken ct) => s.RequestAsync(r, ct));
        care.MapPost("/tests/{id:guid}/result", async (Guid id, HttpRequest request, TestService s, CancellationToken ct) =>
        {
            if (request.HasFormContentType)
            {
                var form = await request.ReadFormAsync(ct);
                var file = form.Files.GetFile("file");
                return await s.RecordResultAsync(id, form["text"].ToString(), file?.ToUpload(), ct);
            }
            var body = request.ContentLength is 0 ? null : await request.ReadFromJsonAsync<RecordResultRequest>(ct);
            return await s.RecordResultAsync(id, body?.Text, null, ct);
        }).DisableAntiforgery();
        // Wave 1: correcting a result entered in error (doctors and nurses, as recording; JSON or multipart with text, reason, keepFile and
        // file). The original is kept and marked; the correction waits for a doctor's review again before the portal shows it.
        care.MapPost("/tests/{id:guid}/amend", async (Guid id, HttpRequest request, TestService s, CancellationToken ct) =>
        {
            if (request.HasFormContentType)
            {
                var form = await request.ReadFormAsync(ct);
                var file = form.Files.GetFile("file");
                var keep = bool.TryParse(form["keepFile"].ToString(), out var k) && k;
                return await s.AmendResultAsync(id, form["text"].ToString(), file?.ToUpload(), form["reason"].ToString(), keep, ct);
            }
            var body = request.ContentLength is 0 ? null : await request.ReadFromJsonAsync<AmendResultRequest>(ct);
            return await s.AmendResultAsync(id, body?.Text, null, body?.Reason, body?.KeepFile == true, ct);
        }).DisableAntiforgery();
        care.MapGet("/tests/{id:guid}/file", (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, TestService s, CancellationToken ct) =>
            s.FileLinkAsync(id, reason, ct));
        // Post-build: a doctor or the director reviews a result before the portal shows it (and the patient is told); the list of results
        // waiting for review (no description or result text).
        // Wave 2: the file of a corrected (superseded) result, as for the current file: a logged clinical read that answers a signed link.
        care.MapGet("/tests/{id:guid}/superseded/{amendmentId:guid}/file", (Guid id, Guid amendmentId,
            [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, TestService s, CancellationToken ct) => s.SupersededFileLinkAsync(id, amendmentId, reason, ct));
        care.MapPost("/tests/{id:guid}/review",(Guid id, TestService s, CancellationToken ct) => s.ReviewAsync(id, ct));
        care.MapGet("/tests/awaiting-review", (TestService s, CancellationToken ct) => s.AwaitingReviewAsync(ct));
        // The signed result-file link carries its own proof (issued after a logged clinical read), so it sits outside the signed-in group.
        app.MapGet("/api/care/result-files/{id:guid}/{expires:long}/{signature}", async (Guid id, long expires, string signature, TestService s,
            HttpContext http, CancellationToken ct) =>
        {
            var file = await s.FileByLinkAsync(id, expires, signature, ct);
            if (file is null) return Results.NotFound();
            http.Response.Headers.CacheControl = "private, no-store";
            return file.RedirectUrl is { } url ? Results.Redirect(url) : Results.Stream(file.Content!, file.ContentType);
        }).AllowAnonymous().ExcludeFromDescription().WithTags("Care");
        app.MapGet("/api/care/superseded-result-files/{id:guid}/{expires:long}/{signature}", async (Guid id, long expires, string signature, TestService s,
            HttpContext http, CancellationToken ct) =>
        {
            var file = await s.SupersededFileByLinkAsync(id, expires, signature, ct);
            if (file is null) return Results.NotFound();
            http.Response.Headers.CacheControl = "private, no-store";
            return file.RedirectUrl is { } url ? Results.Redirect(url) : Results.Stream(file.Content!, file.ContentType);
        }).AllowAnonymous().ExcludeFromDescription().WithTags("Care");

        // Wave 4, lab: every member reads the catalogue (no patient data); leadership and lab scientists edit it. The worklist, one order
        // (a logged department read), sample collection, the label (logged) and structured results are the lab's: clinical staff and lab
        // scientists. Turnaround: the lab and leadership. Roles are checked in LabService through CareAccess.
        care.MapGet("/lab/tests", (bool? active, LabService s, CancellationToken ct) => s.ListTestsAsync(active, ct));
        care.MapPost("/lab/tests", (SaveLabTestRequest r, LabService s, CancellationToken ct) => s.CreateTestAsync(r, ct));
        care.MapPut("/lab/tests/{id:guid}", (Guid id, SaveLabTestRequest r, LabService s, CancellationToken ct) => s.UpdateTestAsync(id, r, ct));
        care.MapGet("/lab/worklist", (LabStage? stage, LabService s, CancellationToken ct) => s.WorklistAsync(stage, ct));
        // Wave 4 review: a doctor or nurse opening an order (or its label) needs a care relationship or the emergency reason header, as for
        // any clinical read; the lab scientist and the director don't.
        care.MapGet("/lab/orders/{id:guid}", (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, LabService s, CancellationToken ct) =>
            s.GetOrderAsync(id, reason, ct));
        care.MapPost("/lab/orders/{id:guid}/collect", (Guid id, LabService s, CancellationToken ct) => s.CollectAsync(id, ct));
        care.MapGet("/lab/orders/{id:guid}/label.pdf", async (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, LabService s,
            HttpContext http, CancellationToken ct) =>
        {
            var (pdf, name) = await s.LabelAsync(id, reason, ct);
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(pdf, "application/pdf", name);
        });
        care.MapPost("/lab/orders/{id:guid}/results", (Guid id, EnterLabResultsRequest r, LabService s, CancellationToken ct) => s.EnterResultsAsync(id, r, ct));
        care.MapPost("/lab/orders/{id:guid}/amend", (Guid id, AmendLabResultsRequest r, LabService s, CancellationToken ct) => s.AmendResultsAsync(id, r, ct));
        care.MapGet("/lab/turnaround", (DateOnly? from, DateOnly? to, LabService s, CancellationToken ct) => s.TurnaroundAsync(from, to, ct));

        // Wave 4, pharmacy stock: pharmacists and leadership manage items, receipts and counts and read the stock reports and alerts (stock,
        // never a patient). Dispensing is for pharmacists and clinical staff: the queue (no drug names), one prescription (a logged department
        // read) and the dispense itself (first expiry first out, under the item locks). Roles are checked in PharmacyService.
        care.MapGet("/pharmacy/items", (bool? active, PharmacyService s, CancellationToken ct) => s.ItemsAsync(active, ct));
        care.MapPost("/pharmacy/items", (SaveStockItemRequest r, PharmacyService s, CancellationToken ct) => s.CreateItemAsync(r, ct));
        care.MapGet("/pharmacy/items/{id:guid}", (Guid id, PharmacyService s, CancellationToken ct) => s.ItemAsync(id, ct));
        care.MapPut("/pharmacy/items/{id:guid}", (Guid id, SaveStockItemRequest r, PharmacyService s, CancellationToken ct) => s.UpdateItemAsync(id, r, ct));
        care.MapGet("/pharmacy/items/{id:guid}/batches", (Guid id, bool? all, PharmacyService s, CancellationToken ct) => s.BatchesAsync(id, all == true, ct));
        care.MapGet("/pharmacy/receipts", (PharmacyService s, CancellationToken ct) => s.ReceiptsAsync(ct));
        care.MapPost("/pharmacy/receipts", (ReceiveStockRequest r, PharmacyService s, CancellationToken ct) => s.ReceiveAsync(r, ct));
        care.MapPost("/pharmacy/counts", (StockCountRequest r, PharmacyService s, CancellationToken ct) => s.CountAsync(r, ct));
        care.MapGet("/pharmacy/movements", (DateOnly? from, DateOnly? to, Guid? itemId, PharmacyService s, CancellationToken ct) =>
            s.MovementsAsync(from, to, itemId, ct));
        care.MapGet("/pharmacy/expiring", (int? days, PharmacyService s, CancellationToken ct) => s.ExpiringAsync(days, ct));
        care.MapGet("/pharmacy/alerts", (PharmacyService s, CancellationToken ct) => s.AlertsAsync(ct));
        care.MapGet("/pharmacy/queue", (PharmacyService s, CancellationToken ct) => s.QueueAsync(ct));
        care.MapGet("/pharmacy/prescriptions/{id:guid}", (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, PharmacyService s,
            CancellationToken ct) => s.PrescriptionAsync(id, reason, ct)); // a doctor or nurse: a care relationship or the reason header
        care.MapPost("/pharmacy/prescriptions/{id:guid}/dispense", (Guid id, DispenseRequest r, PharmacyService s, CancellationToken ct) =>
            s.DispenseAsync(id, r, ct));

        // Wave 4, HMO claims (the owner chose one generic claim file for any HMO). Every member reads the HMO list; the cashier and the
        // director edit it, split bills, make and track claims, record the HMO's payments and read the debtors report (the support view reads
        // the list and the report only). A patient's cover is the desk's, the cashier's and leadership's, each read written to the access log.
        // Roles are checked in HmoService.
        care.MapGet("/hmo/providers", (bool? active, HmoService s, CancellationToken ct) => s.ProvidersAsync(active, ct));
        care.MapPost("/hmo/providers", (SaveHmoProviderRequest r, HmoService s, CancellationToken ct) => s.CreateProviderAsync(r, ct));
        care.MapPut("/hmo/providers/{id:guid}", (Guid id, SaveHmoProviderRequest r, HmoService s, CancellationToken ct) => s.UpdateProviderAsync(id, r, ct));
        care.MapGet("/patients/{id:guid}/hmo-cover", (Guid id, HmoService s, CancellationToken ct) => s.CoverAsync(id, ct));
        care.MapPut("/patients/{id:guid}/hmo-cover", (Guid id, SaveHmoCoverRequest r, HmoService s, CancellationToken ct) => s.SaveCoverAsync(id, r, ct));
        care.MapDelete("/patients/{id:guid}/hmo-cover", async (Guid id, HmoService s, CancellationToken ct) =>
        {
            await s.RemoveCoverAsync(id, ct);
            return Results.NoContent();
        });
        care.MapPost("/bills/{id:guid}/hmo", (Guid id, HmoSplitRequest r, HmoService s, CancellationToken ct) => s.SplitAsync(id, r, ct));
        care.MapGet("/hmo/claims", (Guid? providerId, HmoClaimStatus? status, HmoService s, CancellationToken ct) => s.ClaimsAsync(providerId, status, ct));
        care.MapPost("/hmo/claims", (CreateHmoClaimRequest r, HmoService s, CancellationToken ct) => s.CreateClaimAsync(r, ct));
        care.MapGet("/hmo/claims/{id:guid}", (Guid id, HmoService s, CancellationToken ct) => s.GetClaimAsync(id, ct));
        care.MapDelete("/hmo/claims/{id:guid}", async (Guid id, HmoService s, CancellationToken ct) =>
        {
            await s.DiscardClaimAsync(id, ct);
            return Results.NoContent();
        });
        care.MapPost("/hmo/claims/{id:guid}/status", (Guid id, HmoClaimStatusRequest r, HmoService s, CancellationToken ct) => s.SetStatusAsync(id, r, ct));
        care.MapPost("/hmo/claims/{id:guid}/payments", (Guid id, HmoPaymentRequest r, HmoService s, CancellationToken ct) => s.RecordPaymentAsync(id, r, ct));
        care.MapPost("/hmo/claims/{id:guid}/move-to-patient", (Guid id, HmoService s, CancellationToken ct) => s.MoveToPatientAsync(id, ct));
        care.MapGet("/hmo/claims/{id:guid}/claim.pdf", async (Guid id, HmoService s, HttpContext http, CancellationToken ct) =>
        {
            var (pdf, name) = await s.ClaimPdfAsync(id, ct);
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(pdf, "application/pdf", name);
        });
        care.MapGet("/hmo/claims/{id:guid}/claim.csv", async (Guid id, HmoService s, HttpContext http, CancellationToken ct) =>
        {
            var (csv, name) = await s.ClaimCsvAsync(id, ct);
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(csv, "text/csv", name);
        });
        care.MapGet("/hmo/debtors", (HmoService s, CancellationToken ct) => s.DebtorsAsync(ct));
        care.MapGet("/hmo/debtors.csv", async (HmoService s, CancellationToken ct) => Results.File(await s.DebtorsCsvAsync(ct), "text/csv", "hmo-debtors.csv"));

        // Wave 4, maternity: clinical only (doctors, nurses and midwives, the director). Every read and write opens the record through
        // RecordGuard (area maternity): a care relationship, or the X-Care-Reason header with the director's notice. Doctors review visits.
        care.MapGet("/patients/{id:guid}/pregnancies", (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, MaternityService s,
            CancellationToken ct) => s.ListAsync(id, reason, ct));
        care.MapPost("/patients/{id:guid}/pregnancies", (Guid id, SavePregnancyRequest r, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason,
            MaternityService s, CancellationToken ct) => s.CreateAsync(id, r, reason, ct));
        care.MapGet("/pregnancies/{id:guid}", (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, MaternityService s, CancellationToken ct) =>
            s.CardAsync(id, reason, ct));
        care.MapPut("/pregnancies/{id:guid}", (Guid id, SavePregnancyRequest r, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason,
            MaternityService s, CancellationToken ct) => s.UpdateAsync(id, r, reason, ct));
        care.MapPost("/pregnancies/{id:guid}/end", (Guid id, EndPregnancyRequest r, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason,
            MaternityService s, CancellationToken ct) => s.EndAsync(id, r, reason, ct));
        care.MapPost("/pregnancies/{id:guid}/antenatal-visits", (Guid id, AntenatalVisitRequest r, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason,
            MaternityService s, CancellationToken ct) => s.AddVisitAsync(id, r, reason, ct));
        care.MapPost("/antenatal-visits/{id:guid}/review", (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, MaternityService s,
            CancellationToken ct) => s.ReviewAsync(id, reason, ct));
        care.MapPost("/pregnancies/{id:guid}/delivery", (Guid id, DeliveryRequest r, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason,
            MaternityService s, CancellationToken ct) => s.DeliverAsync(id, r, reason, ct));
        care.MapPost("/pregnancies/{id:guid}/postnatal-checks", (Guid id, PostnatalCheckRequest r, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason,
            MaternityService s, CancellationToken ct) => s.AddPostnatalAsync(id, r, reason, ct));

        // Wave 4, theatre: rooms (every member reads, leadership sets up). Procedures are clinical (doctors, nurses, the director) and open
        // the record through RecordGuard (area theatre); the operation note is the surgeon's or the director's. The day's list (JSON and
        // PDF) is clinical and logs a theatre read per patient on it.
        care.MapGet("/theatre/rooms", (TheatreService s, CancellationToken ct) => s.RoomsAsync(ct));
        care.MapPost("/theatre/rooms", (SaveTheatreRoomRequest r, TheatreService s, CancellationToken ct) => s.CreateRoomAsync(r, ct));
        care.MapPut("/theatre/rooms/{id:guid}", (Guid id, SaveTheatreRoomRequest r, TheatreService s, CancellationToken ct) => s.UpdateRoomAsync(id, r, ct));
        care.MapGet("/theatre/staff", (TheatreService s, CancellationToken ct) => s.StaffAsync(ct));
        care.MapGet("/theatre/list", (DateOnly? date, TheatreService s, CancellationToken ct) => s.ListAsync(date, ct));
        care.MapGet("/theatre/list.pdf", async (DateOnly? date, TheatreService s, HttpContext http, CancellationToken ct) =>
        {
            var (pdf, name) = await s.ListPdfAsync(date, ct);
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(pdf, "application/pdf", name);
        });
        care.MapPost("/theatre/procedures", (BookProcedureRequest r, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, TheatreService s,
            CancellationToken ct) => s.BookAsync(r, reason, ct));
        care.MapGet("/theatre/procedures/{id:guid}", (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, TheatreService s,
            CancellationToken ct) => s.GetAsync(id, reason, ct));
        care.MapPut("/theatre/procedures/{id:guid}", (Guid id, BookProcedureRequest r, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason,
            TheatreService s, CancellationToken ct) => s.UpdateAsync(id, r, reason, ct));
        care.MapPut("/theatre/procedures/{id:guid}/charges", (Guid id, ProcedureChargesRequest r, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason,
            TheatreService s, CancellationToken ct) => s.SetChargesAsync(id, r, reason, ct));
        care.MapPost("/theatre/procedures/{id:guid}/cancel", (Guid id, CancelProcedureRequest r, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason,
            TheatreService s, CancellationToken ct) => s.CancelAsync(id, r, reason, ct));
        care.MapPost("/theatre/procedures/{id:guid}/checklist", (Guid id, ChecklistTickRequest r, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason,
            TheatreService s, CancellationToken ct) => s.TickAsync(id, r, reason, ct));
        care.MapPut("/theatre/procedures/{id:guid}/operation-note", (Guid id, OperationNoteRequest r, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason,
            TheatreService s, CancellationToken ct) => s.SaveNoteAsync(id, r, reason, ct));
        care.MapPost("/theatre/procedures/{id:guid}/operation-note/sign", (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason,
            TheatreService s, CancellationToken ct) => s.SignNoteAsync(id, reason, ct));
        care.MapPost("/theatre/procedures/{id:guid}/complete", (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, TheatreService s,
            CancellationToken ct) => s.CompleteAsync(id, reason, ct));
        care.MapGet("/patients/{id:guid}/procedures", (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, TheatreService s,
            CancellationToken ct) => s.ForPatientAsync(id, reason, ct));

        // Wave 4, telemedicine (Daily): whether video is on (every member), and the doctor's join of a video appointment (the appointment's
        // doctor or the director), which checks the patient in and hands back the private room and an owner token.
        care.MapGet("/video/settings", (TelemedicineService s, CancellationToken ct) => s.SettingsAsync(ct));
        care.MapPost("/appointments/{id:guid}/video/join", (Guid id, TelemedicineService s, CancellationToken ct) => s.DoctorJoinAsync(id, ct));

        // Bills: everyone reads (clinical references only for clinical staff); the cashier or leadership adds manual lines and removes lines.
        // Wave 1: ?q= (bill number, patient number or name) and paging (?offset=&limit=, at most 200 a page).
        care.MapGet("/bills", (Guid? patientId, BillStatus? status, string? q, int? offset, int? limit, BillingService s, CancellationToken ct) =>
            s.ListAsync(patientId, status, q, offset, limit, ct));
        care.MapGet("/bills/{id:guid}", (Guid id, BillingService s, CancellationToken ct) => s.GetAsync(id, ct));
        care.MapPost("/bills/{id:guid}/lines", (Guid id, AddBillLineRequest r, BillingService s, CancellationToken ct) => s.AddManualLineAsync(id, r, ct));
        care.MapPost("/bills/{id:guid}/lines/{lineId:guid}/remove", (Guid id, Guid lineId, RemoveBillLineRequest r, BillingService s, CancellationToken ct) =>
            s.RemoveLineAsync(id, lineId, r, ct));

        // Wards and beds: everyone reads (bed status and demographics only); leadership sets them up (active beds count against the plan,
        // 402 above it). Front desk and clinical staff mark a cleaned bed ready.
        care.MapGet("/wards", (WardService s, CancellationToken ct) => s.ListAsync(ct));
        care.MapPost("/wards", (SaveWardRequest r, WardService s, CancellationToken ct) => s.CreateAsync(r, ct)).RequireAuthorization(leadership);
        care.MapPut("/wards/{id:guid}", (Guid id, SaveWardRequest r, WardService s, CancellationToken ct) => s.UpdateAsync(id, r, ct))
            .RequireAuthorization(leadership);
        care.MapDelete("/wards/{id:guid}", async (Guid id, WardService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(id, ct);
            return Results.NoContent();
        }).RequireAuthorization(leadership);
        care.MapGet("/wards/{id:guid}/beds", (Guid id, WardService s, CancellationToken ct) => s.BedsAsync(id, ct));
        care.MapPost("/wards/{id:guid}/beds", (Guid id, SaveBedRequest r, WardService s, CancellationToken ct) => s.AddBedAsync(id, r, ct))
            .RequireAuthorization(leadership);
        care.MapPut("/wards/{id:guid}/beds/{bedId:guid}", (Guid id, Guid bedId, SaveBedRequest r, WardService s, CancellationToken ct) =>
            s.UpdateBedAsync(id, bedId, r, ct)).RequireAuthorization(leadership);
        care.MapDelete("/wards/{id:guid}/beds/{bedId:guid}", async (Guid id, Guid bedId, WardService s, CancellationToken ct) =>
        {
            await s.DeleteBedAsync(id, bedId, ct);
            return Results.NoContent();
        }).RequireAuthorization(leadership);
        care.MapPost("/beds/{id:guid}/ready", (Guid id, WardService s, CancellationToken ct) => s.ReadyAsync(id, ct));
        care.MapGet("/bed-board", (WardService s, CancellationToken ct) => s.BedBoardAsync(ct));
        care.MapGet("/wards/{id:guid}/patients", (Guid id, WardService s, CancellationToken ct) => s.PatientsAsync(id, ct));

        // Admissions: a doctor admits (reason and admitting diagnosis are clinical); the desk assigns the bed and records the deposit (a
        // real payment with a receipt); the desk or clinical staff transfer. One admission's clinical fields are a RecordGuard read.
        care.MapPost("/admissions", (AdmitRequest r, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, AdmissionService s, CancellationToken ct) =>
            s.AdmitAsync(r, reason, ct));
        care.MapGet("/admissions/{id:guid}", (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, AdmissionService s, CancellationToken ct) =>
            s.GetAsync(id, reason, ct));
        care.MapPost("/admissions/{id:guid}/bed", (Guid id, AssignBedRequest r, AdmissionService s, CancellationToken ct) => s.AssignBedAsync(id, r, ct));
        care.MapPost("/admissions/{id:guid}/transfer", (Guid id, TransferRequest r, AdmissionService s, CancellationToken ct) => s.TransferAsync(id, r, ct));
        // Task 16: the admitting doctor or the director adds a covering doctor to the care team (a live care relationship, ending like the
        // admitting doctor's) or ends one. Audited with ids only.
        // Task 19: clinical staff read the care team (doctors' names only; not a record open).
        care.MapGet("/admissions/{id:guid}/care-team", (Guid id, AdmissionService s, CancellationToken ct) => s.CareTeamAsync(id, ct));
        care.MapPost("/admissions/{id:guid}/care-team", (Guid id, CareTeamRequest r, AdmissionService s, CancellationToken ct) =>
            s.AddCoveringDoctorAsync(id, r, ct));
        care.MapDelete("/admissions/{id:guid}/care-team/{userId:guid}", async (Guid id, Guid userId, AdmissionService s, CancellationToken ct) =>
        {
            await s.RemoveCoveringDoctorAsync(id, userId, ct);
            return Results.NoContent();
        });

        // Ward care: nurses, doctors and the director write nursing notes, fluids and doses; doctors and the director write ward rounds
        // (signed as consultations are). Writes need a care relationship with the admission (or the director) and an admitted patient;
        // reads are clinical opens through RecordGuard (X-Care-Reason header for emergency access).
        care.MapPost("/admissions/{id:guid}/nursing-notes", (Guid id, NursingNoteRequest r, WardCareService s, CancellationToken ct) =>
            s.AddNursingNoteAsync(id, r, ct));
        care.MapGet("/admissions/{id:guid}/nursing-notes", (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, WardCareService s,
            CancellationToken ct) => s.NursingNotesAsync(id, reason, ct));
        care.MapPost("/admissions/{id:guid}/fluids", (Guid id, FluidRequest r, WardCareService s, CancellationToken ct) => s.AddFluidAsync(id, r, ct));
        care.MapGet("/admissions/{id:guid}/fluids", (Guid id, DateOnly? date, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, WardCareService s,
            CancellationToken ct) => s.FluidsAsync(id, date, reason, ct));
        care.MapPost("/admissions/{id:guid}/ward-rounds", (Guid id, WardRoundRequest r, WardCareService s, CancellationToken ct) => s.StartRoundAsync(id, r, ct));
        care.MapGet("/admissions/{id:guid}/ward-rounds", (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, WardCareService s,
            CancellationToken ct) => s.WardRoundsAsync(id, reason, ct));
        care.MapPut("/ward-rounds/{id:guid}", (Guid id, WardRoundRequest r, WardCareService s, CancellationToken ct) => s.SaveRoundAsync(id, r, ct));
        care.MapPost("/ward-rounds/{id:guid}/sign", (Guid id, WardCareService s, CancellationToken ct) => s.SignRoundAsync(id, ct));
        care.MapGet("/admissions/{id:guid}/medication-chart", (Guid id, DateOnly? date, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason,
            WardCareService s, CancellationToken ct) => s.MedicationChartAsync(id, date, reason, ct));
        care.MapPost("/doses/{id:guid}", (Guid id, RecordDoseRequest r, WardCareService s, CancellationToken ct) => s.RecordDoseAsync(id, r, ct));
        // Wave 1: an as-needed (PRN) dose given now, and the ward's vital signs chart (the same writers as nursing notes; reads are opens).
        care.MapPost("/admissions/{id:guid}/prn-doses", (Guid id, RecordAsNeededDoseRequest r, WardCareService s, CancellationToken ct) =>
            s.RecordAsNeededDoseAsync(id, r, ct));
        care.MapPost("/admissions/{id:guid}/vitals", (Guid id, WardVitalsRequest r, WardCareService s, CancellationToken ct) => s.AddVitalsAsync(id, r, ct));
        care.MapGet("/admissions/{id:guid}/vitals", (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, WardCareService s,
            CancellationToken ct) => s.VitalsAsync(id, reason, ct));
        // The author discards an unsigned ward-round draft (before discharge).
        care.MapPost("/ward-rounds/{id:guid}/discard", async (Guid id, WardCareService s, CancellationToken ct) =>
        {
            await s.DiscardRoundAsync(id, ct);
            return Results.NoContent();
        });

        // Discharge: the admission's doctor writes and signs the discharge summary (clinical text, read through RecordGuard) and discharges
        // the patient (bed to Cleaning, bill final, assignments ended, future doses stopped). The admissions list (current and recent) is for
        // leadership and clinical staff, demographics, bed and status only. The PDF is a clinical read (area pdf).
        care.MapGet("/admissions", (AdmissionStatus? status, DischargeService s, CancellationToken ct) => s.ListAsync(status, ct));
        care.MapGet("/admissions/{id:guid}/discharge-summary", (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, DischargeService s,
            CancellationToken ct) => s.GetSummaryAsync(id, reason, ct));
        care.MapPut("/admissions/{id:guid}/discharge-summary", (Guid id, SaveDischargeSummaryRequest r, Guid? draftId, DischargeService s, CancellationToken ct) =>
            s.SaveSummaryAsync(id, r, draftId, ct)); // ?draftId= the draft being edited: refused once it was discarded
        care.MapPost("/admissions/{id:guid}/discharge-summary/sign", (Guid id, DischargeService s, CancellationToken ct) => s.SignSummaryAsync(id, ct));
        // The director takes over an unsigned draft; the author or the director discards one.
        care.MapPost("/admissions/{id:guid}/discharge-summary/take-over", (Guid id, DischargeService s, CancellationToken ct) => s.TakeOverSummaryAsync(id, ct));
        care.MapPost("/admissions/{id:guid}/discharge-summary/discard", async (Guid id, DischargeService s, CancellationToken ct) =>
        {
            await s.DiscardSummaryAsync(id, ct);
            return Results.NoContent();
        });
        care.MapPost("/admissions/{id:guid}/discharge", (Guid id, DischargeRequest r, DischargeService s, CancellationToken ct) => s.DischargeAsync(id, r, ct));
        care.MapGet("/admissions/{id:guid}/discharge.pdf", async (Guid id, [FromHeader(Name = RecordGuard.ReasonHeader)] string? reason, DischargeService s,
            HttpContext http, CancellationToken ct) =>
        {
            var (pdf, name) = await s.PdfAsync(id, reason, ct);
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(pdf, "application/pdf", name);
        });

        // Payments (Task 11). The cashier and leadership record desk payments (an Idempotency-Key header or body field makes a retry return
        // the first payment) and reverse them with a reason; leadership grants discounts and waivers; every member prints a receipt (no bill
        // lines, nothing clinical). The cashier or leadership can ask Paystack about an online checkout.
        care.MapPost("/bills/{id:guid}/payments", (Guid id, DeskPaymentRequest r, [FromHeader(Name = "Idempotency-Key")] string? key, PaymentService s,
            CancellationToken ct) => s.RecordAtDeskAsync(id, r, key, ct));
        care.MapPost("/payments/{id:guid}/reverse", (Guid id, ReverseCarePaymentRequest r, PaymentService s, CancellationToken ct) => s.ReverseForStaffAsync(id, r, ct));
        care.MapGet("/payments/{id:guid}/receipt.pdf", async (Guid id, PaymentService s, HttpContext http, CancellationToken ct) =>
        {
            var (pdf, name) = await s.ReceiptAsync(id, ct);
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(pdf, "application/pdf", name);
        });
        care.MapPost("/bills/{id:guid}/adjustments", (Guid id, AdjustBillRequest r, BillingService s, CancellationToken ct) => s.AdjustAsync(id, r, ct))
            .RequireAuthorization(leadership);
        care.MapPost("/bills/{id:guid}/reviewed", (Guid id, BillingService s, CancellationToken ct) => s.MarkReviewedAsync(id, ct));
        care.MapPost("/payments/online/{reference}/verify", (string reference, OnlinePaymentService s, CancellationToken ct) => s.VerifyForStaffAsync(reference, ct));

        // The clinic's own Paystack key (money goes straight to the clinic): the medical director only, on the Clinic plan or higher (402
        // otherwise). Stored encrypted, never returned.
        care.MapGet("/settings/paystack", (OnlinePaymentService s, CancellationToken ct) => s.GetPaystackAsync(ct)).RequireAuthorization(Policies.Owner);
        care.MapPut("/settings/paystack", (CarePaystackKeyRequest r, OnlinePaymentService s, CancellationToken ct) => s.SetPaystackKeyAsync(r, ct))
            .RequireAuthorization(Policies.Owner);
        care.MapDelete("/settings/paystack", async (bool? force, OnlinePaymentService s, CancellationToken ct) =>
        {
            await s.RemovePaystackKeyAsync(force == true, ct);
            return Results.NoContent();
        }).RequireAuthorization(Policies.Owner);

        // Reports (Task 12): the cashier and leadership (checked in the service). Money, methods, price categories and demographics only;
        // each has a CSV (formula-safe cells, a byte order mark, local phone numbers).
        care.MapGet("/reports/takings", (DateOnly? from, DateOnly? to, CareReportService s, CancellationToken ct) => s.TakingsAsync(from, to, ct));
        care.MapGet("/reports/takings.csv", async (DateOnly? from, DateOnly? to, CareReportService s, CancellationToken ct) =>
            Results.File(await s.TakingsCsvAsync(from, to, ct), "text/csv", "takings.csv"));
        care.MapGet("/reports/debtors", (CareReportService s, CancellationToken ct) => s.DebtorsAsync(ct));
        care.MapGet("/reports/debtors.csv", async (CareReportService s, CancellationToken ct) =>
            Results.File(await s.DebtorsCsvAsync(ct), "text/csv", "debtors.csv"));
        care.MapGet("/reports/revenue", (DateOnly? from, DateOnly? to, CareReportService s, CancellationToken ct) => s.RevenueAsync(from, to, ct));
        care.MapGet("/reports/revenue.csv", async (DateOnly? from, DateOnly? to, CareReportService s, CancellationToken ct) =>
            Results.File(await s.RevenueCsvAsync(from, to, ct), "text/csv", "revenue.csv"));
        care.MapGet("/reports/deposits", (CareReportService s, CancellationToken ct) => s.DepositsAsync(ct));
        care.MapGet("/reports/deposits.csv", async (CareReportService s, CancellationToken ct) =>
            Results.File(await s.DepositsCsvAsync(ct), "text/csv", "deposits.csv"));
        // Task 16: the medical director's list of unsigned drafts (consultations on Done visits, ward rounds, discharge summaries): patient
        // number, doctor, date and age only, never the note text.
        care.MapGet("/reports/unsigned-drafts", (CareReportService s, CancellationToken ct) => s.UnsignedDraftsAsync(ct));

        // Excel/CSV import through the shared engine (care kinds only). Each kind's access check is its screen's; the preview holds the
        // demographic columns for 30 minutes for the uploader, and the confirm saves every row or none (a repeat confirm returns the result).
        care.MapGet("/imports/{kind}/template.xlsx", async (string kind, Saas.Application.School.Imports.ImportEngine s, CancellationToken ct) =>
        {
            var file = await s.TemplateAsync(Saas.Application.Billing.Products.Care, kind, Saas.Application.School.Imports.ImportScope.Empty, csv: false, ct);
            return Results.File(file.Content, file.ContentType, file.FileName);
        });
        care.MapGet("/imports/{kind}/template.csv", async (string kind, Saas.Application.School.Imports.ImportEngine s, CancellationToken ct) =>
        {
            var file = await s.TemplateAsync(Saas.Application.Billing.Products.Care, kind, Saas.Application.School.Imports.ImportScope.Empty, csv: true, ct);
            return Results.File(file.Content, file.ContentType, file.FileName);
        });
        care.MapPost("/imports/{kind}/preview", (string kind, IFormFile? file, Saas.Application.School.Imports.ImportEngine s, CancellationToken ct) =>
            s.PreviewAsync(Saas.Application.Billing.Products.Care, kind, Saas.Application.School.Imports.ImportScope.Empty, file?.ToUpload(), ct))
            .DisableAntiforgery().RequireRateLimiting(RateLimits.ImportPreview);
        care.MapPost("/imports/{token}/confirm", (string token, Saas.Application.School.Imports.ImportEngine s, CancellationToken ct) =>
            s.ConfirmAsync(Saas.Application.Billing.Products.Care, token, ct));

        // Each clinic points its own Paystack webhook here; it is signed with that clinic's key.
        app.MapPost("/api/webhooks/paystack/care/{tenantId:guid}", async (Guid tenantId, HttpRequest request, OnlinePaymentService s, CancellationToken ct) =>
        {
            using var reader = new StreamReader(request.Body);
            var body = await reader.ReadToEndAsync(ct);
            var ok = await s.HandleWebhookAsync(tenantId, body, request.Headers["x-paystack-signature"],
                Saas.Infrastructure.Payments.PaystackClient.IsValidSignature, Saas.Infrastructure.Payments.PaystackClient.ParseChargeSuccess, ct);
            return ok ? Results.Ok() : Results.Unauthorized();
        }).AllowAnonymous().RequireRateLimiting(RateLimits.Webhook).WithTags("Webhooks").ExcludeFromDescription();
    }
}
