namespace Rehear.Evc.Audience
{
    public interface IAudienceStateReceiver
    {
    	void ApplyAudienceState(float engagement, float clarity, float valence = 0f);
    }
}
