namespace easyCheckBalance.Models
{
    public class DahabResponse<T>
    {
        public T Data { get; set; }
        public bool Success { get; set; } = true;
        public string Message { get; set; } = string.Empty;

        // True when the failure was on our side (API unreachable, timeout, 5xx), not the customer's input.
        public bool IsSystemError { get; set; }
    }
}
