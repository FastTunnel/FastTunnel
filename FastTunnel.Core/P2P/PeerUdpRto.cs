namespace FastTunnel.Core.P2P;

internal sealed class PeerUdpRto
{
    private const double Alpha = 1.0 / 8.0;
    private const double Beta = 1.0 / 4.0;
    private const int InitialTimeoutMs = 240;
    private const int MinTimeoutMs = 80;
    private const int MaxTimeoutMs = 2400;

    private double _srtt;
    private double _rttvar;
    private bool _hasMeasurement;

    internal void Observe(double milliseconds)
    {
        if (!_hasMeasurement)
        {
            _srtt = milliseconds;
            _rttvar = milliseconds / 2.0;
            _hasMeasurement = true;
            return;
        }

        _rttvar = (1.0 - Beta) * _rttvar + Beta * Math.Abs(_srtt - milliseconds);
        _srtt = (1.0 - Alpha) * _srtt + Alpha * milliseconds;
    }

    internal int TimeoutMilliseconds(int retries)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(retries);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(retries, 6);

        if (!_hasMeasurement)
        {
            double init = (double)InitialTimeoutMs * (1 << retries);
            return (int)Math.Min(init, MaxTimeoutMs);
        }

        double baseTimeout = Math.Ceiling(_srtt + Math.Max(10.0, 4.0 * _rttvar));
        baseTimeout = Math.Clamp(baseTimeout, MinTimeoutMs, MaxTimeoutMs);

        double timeout = baseTimeout * (1 << retries);
        return (int)Math.Min(timeout, MaxTimeoutMs);
    }
}
