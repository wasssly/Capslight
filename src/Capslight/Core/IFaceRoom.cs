namespace Capslight.Core;

/// <summary>
/// Свёрнутый вид, которому нужно освободить место у правого края для лица талисмана (часы сдвигаются влево, маленький
/// эквалайзер гаснет: его роль берут глаза талисмана).
/// </summary>
public interface IFaceRoom
{
    void SetFaceRoom(bool on);
}
