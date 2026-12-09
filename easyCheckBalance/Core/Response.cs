//  ---------------------------------------------------------------------------------
//  Copyright © eDahab. All rights reserved.
//  ---------------------------------------------------------------------------------

namespace easyCheckBalance.Core
{
    public class Response
    {
        public string Text { get; set; }

        public ResponseType ResponseType { get; set; }

        // Set when the session ends (Notification): how it ended, for statistics.
        public string Outcome { get; set; }
        public string Detail { get; set; }
        public Session Session { get; set; }
    }

    public enum ResponseType
    {
        Notification,
        Prompt
    }
}
