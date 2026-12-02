using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Globalization;

namespace OCR_Frontend.Pages
{
    [RequestSizeLimit(110 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 110 * 1024 * 1024)]
    public class GenerateQuestionnaireModel : PageModel
    {
        private const long MaxTosFileSizeBytes = 100 * 1024 * 1024;
        private readonly IHttpClientFactory _httpClientFactory;

        public GenerateQuestionnaireModel(IHttpClientFactory httpClientFactory)
        {
            _httpClientFactory = httpClientFactory;
        }

        /// <summary>Distinct batch titles (each title may represent many PDFs).</summary>
        public List<BatchTitleDto> BatchTitles { get; set; } = new();

        [BindProperty(SupportsGet = true)]
        public string SelectedBatchTitle { get; set; } = string.Empty;

        [BindProperty]
        public int QuestionCount { get; set; } = 10;

        [BindProperty]
        public IFormFile? TosFile { get; set; }

        public string? SuccessMessage { get; set; }
        public string? ErrorMessage { get; set; }
        public bool IsGenerating { get; set; } = false;

        public async Task<IActionResult> OnGetAsync([FromQuery] string? topic = null, [FromQuery] string? SelectedBatchTitle = null)
        {
            string? suggestedTopic = !string.IsNullOrWhiteSpace(topic) ? topic : SelectedBatchTitle;
            if (!string.IsNullOrWhiteSpace(suggestedTopic))
            {
                this.SelectedBatchTitle = suggestedTopic.Trim();
            }

            var client = _httpClientFactory.CreateClient("BackendClient");
            var token  = Request.Cookies["AuthToken"];

            if (string.IsNullOrEmpty(token))
                return RedirectToPage("/Login");
            OCR_Frontend.Helpers.AuthCookieHelper.AttachAuthHeaders(client, Request);

            var response = await client.GetAsync("/api/pdfupload/titles");
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                OCR_Frontend.Helpers.AuthCookieHelper.ClearSessionCookies(Response);
                return RedirectToPage("/Login");
            }
            if (response.IsSuccessStatusCode)
            {
                BatchTitles = await response.Content.ReadFromJsonAsync<List<BatchTitleDto>>() ?? new();

                // If a topic was pre-selected, ensure exact casing matches the option in BatchTitles
                if (!string.IsNullOrWhiteSpace(SelectedBatchTitle) && BatchTitles.Any())
                {
                    var matching = BatchTitles.FirstOrDefault(b => string.Equals(b.Title, SelectedBatchTitle, StringComparison.OrdinalIgnoreCase));
                    if (matching != null)
                    {
                        SelectedBatchTitle = matching.Title;
                    }
                }
            }
            else
            {
                ErrorMessage = "Failed to load uploaded PDF topics.";
            }

            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            var client = _httpClientFactory.CreateClient("BackendClient");
            var token  = Request.Cookies["AuthToken"];

            if (string.IsNullOrEmpty(token))
                return RedirectToPage("/Login");
            OCR_Frontend.Helpers.AuthCookieHelper.AttachAuthHeaders(client, Request);

            // Reload titles in case we return to page on failure
            var titlesResponse = await client.GetAsync("/api/pdfupload/titles");
            if (titlesResponse.IsSuccessStatusCode)
                BatchTitles = await titlesResponse.Content.ReadFromJsonAsync<List<BatchTitleDto>>() ?? new();

            if (string.IsNullOrWhiteSpace(SelectedBatchTitle))
            {
                ErrorMessage = "Please select a valid topic.";
                return Page();
            }

            if (QuestionCount < 1 || QuestionCount > 50)
            {
                ErrorMessage = "Choose a question count between 1 and 50.";
                return Page();
            }

            var tosFile = TosFile;
            if (tosFile == null || tosFile.Length == 0)
            {
                ErrorMessage = "Please upload a Table of Specifications PDF.";
                return Page();
            }

            if (!string.Equals(tosFile.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase))
            {
                ErrorMessage = "The Table of Specifications must be a PDF file.";
                return Page();
            }

            if (tosFile.Length > MaxTosFileSizeBytes)
            {
                ErrorMessage = "The TOS PDF cannot exceed 100 MB.";
                return Page();
            }

            IsGenerating = true;

            using var content = new MultipartFormDataContent();
            content.Add(new StringContent(SelectedBatchTitle), "BatchTitle");
            content.Add(new StringContent(QuestionCount.ToString(CultureInfo.InvariantCulture)), "QuestionCount");

            var tosContent = new StreamContent(tosFile.OpenReadStream());
            tosContent.Headers.ContentType = new MediaTypeHeaderValue(tosFile.ContentType);
            content.Add(tosContent, "tosFile", tosFile.FileName);

            try
            {
                var response = await client.PostAsync("/api/exam/generate-by-title-with-tos", content);

                if (response.IsSuccessStatusCode)
                {
                    SuccessMessage = "Questionnaire generated successfully!";
                    return RedirectToPage("/Questionnaires");
                }
                else
                {
                    ErrorMessage = await OCR_Frontend.Helpers.ApiErrorHelper.ExtractErrorMessageAsync(response, "Failed to generate questionnaire. Please try again.");
                    return Page();
                }
            }
            catch (TaskCanceledException)
            {
                ErrorMessage = "The exam generation request exceeded the 10-minute limit. Please try a smaller batch or fewer PDF lessons.";
                return Page();
            }
            catch (Exception ex)
            {
                ErrorMessage = $"An unexpected error occurred while generating the questionnaire: {ex.Message}";
                return Page();
            }
            finally
            {
                IsGenerating = false;
            }
        }

        public class BatchTitleDto
        {
            public string Title      { get; set; } = string.Empty;
            public List<int> DocumentIds { get; set; } = new();
            public List<string> FileNames { get; set; } = new();
            public int FileCount     { get; set; }
            public DateTime UploadedAt { get; set; }
        }
    }
}
