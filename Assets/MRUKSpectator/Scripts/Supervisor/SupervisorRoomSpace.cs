using Meta.XR.MRUtilityKit;
using UnityEngine;

namespace MRUKSpectator.Supervisor
{
    /// <summary>
    /// Converts between world space and MRUK room-local space so supervisor poses
    /// line up on the PC dollhouse and inside every colocated headset.
    /// </summary>
    public static class SupervisorRoomSpace
    {
        public static MRUKRoom GetActiveRoom()
        {
            if (MRUK.Instance == null) return null;
            MRUKRoom room = MRUK.Instance.GetCurrentRoom();
            if (room == null && MRUK.Instance.Rooms.Count > 0)
            {
                room = MRUK.Instance.Rooms[0];
            }
            return room;
        }

        public static Vector3 WorldToLocalPoint(MRUKRoom room, Vector3 world) =>
            room != null ? room.transform.InverseTransformPoint(world) : world;

        public static Vector3 LocalToWorldPoint(MRUKRoom room, Vector3 local) =>
            room != null ? room.transform.TransformPoint(local) : local;

        public static Vector3 WorldToLocalDirection(MRUKRoom room, Vector3 world) =>
            room != null ? room.transform.InverseTransformDirection(world) : world;

        public static Vector3 LocalToWorldDirection(MRUKRoom room, Vector3 local) =>
            room != null ? room.transform.TransformDirection(local) : local;

        public static Quaternion WorldToLocalRotation(MRUKRoom room, Quaternion world) =>
            room != null ? (Quaternion.Inverse(room.transform.rotation) * world).normalized : world;

        public static Quaternion LocalToWorldRotation(MRUKRoom room, Quaternion local) =>
            room != null ? (room.transform.rotation * local).normalized : local;
    }
}
