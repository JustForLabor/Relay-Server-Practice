namespace Pong.Game
{
    /// <summary>
    /// 응답 분해 막대의 칸 폭(px). 왼쪽부터 Server, Network, Client, 보간 순서이고 전체 폭이 Visible이다.
    /// Response 표시는 Server + Network가 끝나는 자리에 선다(Response = Server + Network).
    /// 모르는 값(NaN)과 음수는 0으로 둔다.
    /// </summary>
    public readonly struct ResponseBar
    {
        public readonly float Server, Network, Client, Interpolation;
        public float ResponseX => Server + Network;
        public float Total => Server + Network + Client + Interpolation;

        private ResponseBar(float server, float network, float client, float interpolation)
        {
            Server = server;
            Network = network;
            Client = client;
            Interpolation = interpolation;
        }

        public static ResponseBar Layout(ResponseBreakdown b, float width)
        {
            double server = Known(b.ServerMs), network = Known(b.NetworkMs), client = Known(b.ClientMs);
            double interpolation = Known(b.VisibleMs - b.ResponseMs - b.ClientMs);
            double total = server + network + client + interpolation;
            if (total <= 0) return default;
            double scale = width / total;
            return new ResponseBar((float)(server * scale), (float)(network * scale), (float)(client * scale),
                (float)(interpolation * scale));
        }

        private static double Known(double value) => double.IsNaN(value) || value < 0 ? 0 : value;
    }
}
