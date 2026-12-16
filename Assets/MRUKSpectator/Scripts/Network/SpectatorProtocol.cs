using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace MRUKSpectator.Network
{
    public enum PacketType : byte
    {
        Ping = 0,
        RoomData = 1,
        PoseData = 2,
        ConnectionAck = 3,
        AssignPlayer = 4,
        SpaceSharingData = 5,
        HandPoseData = 6,
        SpawnMarker = 10,
        DeleteMarker = 11,
        ClearMarkers = 12,
        RequestMarkers = 13,
        WhiteboardDrawLine = 20,
        WhiteboardClear = 21,
        WhiteboardPose = 22,
        WhiteboardVisibility = 23,
        SupervisorState = 30,
        CameraRigPose = 31,
        CameraFrame = 41,
        SpawnArrow = 50,
        SpawnStroke = 51,
        ClearAnnotations = 52,
        UndoAnnotation = 53,
        SpawnModel = 60,
        MoveModel = 61,
        DeleteModel = 62,
        ClearModels = 63
    }

    [Serializable]
    public struct AssignPlayerPacket
    {
        public string playerId;
        public Color32 playerColor;
        public byte role; // 0 = Host, 1 = Guest

        public static byte[] Serialize(AssignPlayerPacket packet)
        {
            using (var ms = new MemoryStream())
            using (var writer = new BinaryWriter(ms))
            {
                writer.Write(packet.playerId ?? "Player_1");
                writer.Write(packet.playerColor.r);
                writer.Write(packet.playerColor.g);
                writer.Write(packet.playerColor.b);
                writer.Write(packet.playerColor.a);
                writer.Write(packet.role);
                return ms.ToArray();
            }
        }

        public static AssignPlayerPacket Deserialize(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var reader = new BinaryReader(ms))
            {
                return new AssignPlayerPacket
                {
                    playerId = reader.ReadString(),
                    playerColor = new Color32(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte()),
                    role = reader.ReadByte()
                };
            }
        }
    }

    [Serializable]
    public struct SpaceSharingDataPacket
    {
        public string groupUuid;
        public string alignmentRoomUuid;
        public Vector3 floorPosition;
        public Quaternion floorRotation;

        public static byte[] Serialize(SpaceSharingDataPacket packet)
        {
            using (var ms = new MemoryStream())
            using (var writer = new BinaryWriter(ms))
            {
                writer.Write(packet.groupUuid ?? string.Empty);
                writer.Write(packet.alignmentRoomUuid ?? string.Empty);
                writer.Write(packet.floorPosition.x);
                writer.Write(packet.floorPosition.y);
                writer.Write(packet.floorPosition.z);
                writer.Write(packet.floorRotation.x);
                writer.Write(packet.floorRotation.y);
                writer.Write(packet.floorRotation.z);
                writer.Write(packet.floorRotation.w);
                return ms.ToArray();
            }
        }

        public static SpaceSharingDataPacket Deserialize(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var reader = new BinaryReader(ms))
            {
                return new SpaceSharingDataPacket
                {
                    groupUuid = reader.ReadString(),
                    alignmentRoomUuid = reader.ReadString(),
                    floorPosition = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    floorRotation = PosePacket.ReadSafeQuaternion(reader)
                };
            }
        }
    }

    [Serializable]
    public struct PosePacket
    {
        public string playerId;
        public Vector3 position;
        public Quaternion rotation;
        public float timestamp;

        public static byte[] Serialize(PosePacket pose)
        {
            using (var ms = new MemoryStream())
            using (var writer = new BinaryWriter(ms))
            {
                writer.Write(pose.playerId ?? "User1");
                writer.Write(pose.position.x);
                writer.Write(pose.position.y);
                writer.Write(pose.position.z);
                writer.Write(pose.rotation.x);
                writer.Write(pose.rotation.y);
                writer.Write(pose.rotation.z);
                writer.Write(pose.rotation.w);
                writer.Write(pose.timestamp);
                return ms.ToArray();
            }
        }

        public static PosePacket Deserialize(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var reader = new BinaryReader(ms))
            {
                PosePacket packet = new PosePacket
                {
                    playerId = reader.ReadString(),
                    position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    rotation = ReadSafeQuaternion(reader),
                    timestamp = reader.ReadSingle()
                };
                return packet;
            }
        }

        internal static Quaternion ReadSafeQuaternion(BinaryReader reader)
        {
            float x = reader.ReadSingle();
            float y = reader.ReadSingle();
            float z = reader.ReadSingle();
            float w = reader.ReadSingle();
            float sqrMag = x * x + y * y + z * z + w * w;
            if (sqrMag < 0.0001f || float.IsNaN(sqrMag) || float.IsInfinity(sqrMag))
            {
                return Quaternion.identity;
            }
            float invMag = 1.0f / Mathf.Sqrt(sqrMag);
            return new Quaternion(x * invMag, y * invMag, z * invMag, w * invMag);
        }
    }

    [Serializable]
    public struct MarkerPacket
    {
        public string markerId;
        public Vector3 localPosition;
        public Quaternion localRotation;
        public Color32 color;
        public string label;
        public float scale;

        public static byte[] Serialize(MarkerPacket marker)
        {
            using (var ms = new MemoryStream())
            using (var writer = new BinaryWriter(ms))
            {
                writer.Write(marker.markerId ?? Guid.NewGuid().ToString("N"));
                writer.Write(marker.localPosition.x);
                writer.Write(marker.localPosition.y);
                writer.Write(marker.localPosition.z);
                writer.Write(marker.localRotation.x);
                writer.Write(marker.localRotation.y);
                writer.Write(marker.localRotation.z);
                writer.Write(marker.localRotation.w);
                writer.Write(marker.color.r);
                writer.Write(marker.color.g);
                writer.Write(marker.color.b);
                writer.Write(marker.color.a);
                writer.Write(marker.label ?? "Marker");
                writer.Write(marker.scale > 0f ? marker.scale : 1f);
                return ms.ToArray();
            }
        }

        public static MarkerPacket Deserialize(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var reader = new BinaryReader(ms))
            {
                return new MarkerPacket
                {
                    markerId = reader.ReadString(),
                    localPosition = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    localRotation = PosePacket.ReadSafeQuaternion(reader),
                    color = new Color32(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte()),
                    label = reader.ReadString(),
                    scale = reader.ReadSingle()
                };
            }
        }
    }

    [Serializable]
    public struct WhiteboardLinePacket
    {
        public Vector2 startUV;
        public Vector2 endUV;
        public Color32 color;
        public byte brushRadius;

        public static byte[] Serialize(WhiteboardLinePacket line)
        {
            using (var ms = new MemoryStream(21))
            using (var writer = new BinaryWriter(ms))
            {
                writer.Write(line.startUV.x);
                writer.Write(line.startUV.y);
                writer.Write(line.endUV.x);
                writer.Write(line.endUV.y);
                writer.Write(line.color.r);
                writer.Write(line.color.g);
                writer.Write(line.color.b);
                writer.Write(line.color.a);
                writer.Write(line.brushRadius);
                return ms.ToArray();
            }
        }

        public static WhiteboardLinePacket Deserialize(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var reader = new BinaryReader(ms))
            {
                return new WhiteboardLinePacket
                {
                    startUV = new Vector2(reader.ReadSingle(), reader.ReadSingle()),
                    endUV = new Vector2(reader.ReadSingle(), reader.ReadSingle()),
                    color = new Color32(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte()),
                    brushRadius = reader.ReadByte()
                };
            }
        }
    }

    [Serializable]
    public struct WhiteboardPosePacket
    {
        public Vector3 localPosition;
        public Quaternion localRotation;
        public Vector3 localScale;

        public static byte[] Serialize(WhiteboardPosePacket pose)
        {
            using (var ms = new MemoryStream(40))
            using (var writer = new BinaryWriter(ms))
            {
                writer.Write(pose.localPosition.x);
                writer.Write(pose.localPosition.y);
                writer.Write(pose.localPosition.z);
                writer.Write(pose.localRotation.x);
                writer.Write(pose.localRotation.y);
                writer.Write(pose.localRotation.z);
                writer.Write(pose.localRotation.w);
                writer.Write(pose.localScale.x);
                writer.Write(pose.localScale.y);
                writer.Write(pose.localScale.z);
                return ms.ToArray();
            }
        }

        public static WhiteboardPosePacket Deserialize(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var reader = new BinaryReader(ms))
            {
                return new WhiteboardPosePacket
                {
                    localPosition = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    localRotation = PosePacket.ReadSafeQuaternion(reader),
                    localScale = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle())
                };
            }
        }
    }

    /// <summary>
    /// PC supervisor presence: drone pose and pointing beam, all in MRUK room-local space.
    /// </summary>
    [Serializable]
    public struct SupervisorStatePacket
    {
        public const byte FlagDroneVisible = 1 << 0;
        public const byte FlagBeamActive = 1 << 1;

        public Vector3 dronePosition;
        public Quaternion droneRotation;
        public byte flags;
        public byte beamTier; // 1 = Nudge, 2 = Point, 3 = Spotlight
        public Vector3 beamPoint;
        public Vector3 beamNormal;
        public Color32 color;

        public bool DroneVisible => (flags & FlagDroneVisible) != 0;
        public bool BeamActive => (flags & FlagBeamActive) != 0;

        public static byte[] Serialize(SupervisorStatePacket state)
        {
            using (var ms = new MemoryStream(62))
            using (var writer = new BinaryWriter(ms))
            {
                writer.Write(state.dronePosition.x);
                writer.Write(state.dronePosition.y);
                writer.Write(state.dronePosition.z);
                writer.Write(state.droneRotation.x);
                writer.Write(state.droneRotation.y);
                writer.Write(state.droneRotation.z);
                writer.Write(state.droneRotation.w);
                writer.Write(state.flags);
                writer.Write(state.beamTier);
                writer.Write(state.beamPoint.x);
                writer.Write(state.beamPoint.y);
                writer.Write(state.beamPoint.z);
                writer.Write(state.beamNormal.x);
                writer.Write(state.beamNormal.y);
                writer.Write(state.beamNormal.z);
                writer.Write(state.color.r);
                writer.Write(state.color.g);
                writer.Write(state.color.b);
                writer.Write(state.color.a);
                return ms.ToArray();
            }
        }

        public static SupervisorStatePacket Deserialize(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var reader = new BinaryReader(ms))
            {
                return new SupervisorStatePacket
                {
                    dronePosition = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    droneRotation = PosePacket.ReadSafeQuaternion(reader),
                    flags = reader.ReadByte(),
                    beamTier = reader.ReadByte(),
                    beamPoint = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    beamNormal = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    color = new Color32(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte())
                };
            }
        }
    }

    /// <summary>
    /// Sent from Quest to PC when the MR user physically grips and repositions the PC Free Rig camera.
    /// </summary>
    [Serializable]
    public struct CameraRigPosePacket
    {
        public byte isGrabbed; // 1 = actively held by MR user, 0 = released
        public Vector3 localPosition;
        public Quaternion localRotation;

        public bool IsGrabbed => isGrabbed != 0;

        public static byte[] Serialize(CameraRigPosePacket packet)
        {
            using (var ms = new MemoryStream(29))
            using (var writer = new BinaryWriter(ms))
            {
                writer.Write(packet.isGrabbed);
                writer.Write(packet.localPosition.x);
                writer.Write(packet.localPosition.y);
                writer.Write(packet.localPosition.z);
                writer.Write(packet.localRotation.x);
                writer.Write(packet.localRotation.y);
                writer.Write(packet.localRotation.z);
                writer.Write(packet.localRotation.w);
                return ms.ToArray();
            }
        }

        public static CameraRigPosePacket Deserialize(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var reader = new BinaryReader(ms))
            {
                return new CameraRigPosePacket
                {
                    isGrabbed = reader.ReadByte(),
                    localPosition = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    localRotation = PosePacket.ReadSafeQuaternion(reader)
                };
            }
        }
    }

    [Serializable]
    public struct HandPosePacket
    {
        public const byte FlagLeftTracked = 1 << 0;
        public const byte FlagRightTracked = 1 << 1;
        public const byte FlagLeftPinching = 1 << 2;
        public const byte FlagRightPinching = 1 << 3;

        public string playerId;
        public byte flags;
        public Vector3 leftLocalPos;
        public Quaternion leftLocalRot;
        public Vector3 rightLocalPos;
        public Quaternion rightLocalRot;

        public bool LeftTracked => (flags & FlagLeftTracked) != 0;
        public bool RightTracked => (flags & FlagRightTracked) != 0;
        public bool LeftPinching => (flags & FlagLeftPinching) != 0;
        public bool RightPinching => (flags & FlagRightPinching) != 0;

        public static byte[] Serialize(HandPosePacket packet)
        {
            using (var ms = new MemoryStream(80))
            using (var writer = new BinaryWriter(ms))
            {
                writer.Write(packet.playerId ?? "Player_1");
                writer.Write(packet.flags);
                writer.Write(packet.leftLocalPos.x);
                writer.Write(packet.leftLocalPos.y);
                writer.Write(packet.leftLocalPos.z);
                writer.Write(packet.leftLocalRot.x);
                writer.Write(packet.leftLocalRot.y);
                writer.Write(packet.leftLocalRot.z);
                writer.Write(packet.leftLocalRot.w);
                writer.Write(packet.rightLocalPos.x);
                writer.Write(packet.rightLocalPos.y);
                writer.Write(packet.rightLocalPos.z);
                writer.Write(packet.rightLocalRot.x);
                writer.Write(packet.rightLocalRot.y);
                writer.Write(packet.rightLocalRot.z);
                writer.Write(packet.rightLocalRot.w);
                return ms.ToArray();
            }
        }

        public static HandPosePacket Deserialize(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var reader = new BinaryReader(ms))
            {
                return new HandPosePacket
                {
                    playerId = reader.ReadString(),
                    flags = reader.ReadByte(),
                    leftLocalPos = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    leftLocalRot = PosePacket.ReadSafeQuaternion(reader),
                    rightLocalPos = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    rightLocalRot = PosePacket.ReadSafeQuaternion(reader)
                };
            }
        }
    }

    [Serializable]
    public struct CameraFramePacket
    {
        public string playerId;
        public Vector3 camLocalPos;
        public Quaternion camLocalRot;
        public float verticalFovDegrees;
        public float aspect;
        public byte[] jpegBytes;

        public static byte[] Serialize(CameraFramePacket packet)
        {
            int jpegLen = packet.jpegBytes != null ? packet.jpegBytes.Length : 0;
            using (var ms = new MemoryStream(64 + jpegLen))
            using (var writer = new BinaryWriter(ms))
            {
                writer.Write(packet.playerId ?? "Player_1");
                writer.Write(packet.camLocalPos.x);
                writer.Write(packet.camLocalPos.y);
                writer.Write(packet.camLocalPos.z);
                writer.Write(packet.camLocalRot.x);
                writer.Write(packet.camLocalRot.y);
                writer.Write(packet.camLocalRot.z);
                writer.Write(packet.camLocalRot.w);
                writer.Write(packet.verticalFovDegrees);
                writer.Write(packet.aspect);
                writer.Write(jpegLen);
                if (jpegLen > 0)
                {
                    writer.Write(packet.jpegBytes, 0, jpegLen);
                }
                return ms.ToArray();
            }
        }

        public static CameraFramePacket Deserialize(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var reader = new BinaryReader(ms))
            {
                string playerId = reader.ReadString();
                Vector3 camPos = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                Quaternion camRot = PosePacket.ReadSafeQuaternion(reader);
                float vFov = reader.ReadSingle();
                float aspect = reader.ReadSingle();
                int jpegLen = reader.ReadInt32();
                if (jpegLen < 0 || jpegLen > 8 * 1024 * 1024)
                {
                    throw new InvalidDataException($"Invalid CameraFrame JPEG size: {jpegLen}");
                }
                byte[] jpegBytes = jpegLen > 0 ? reader.ReadBytes(jpegLen) : Array.Empty<byte>();
                if (jpegBytes.Length != jpegLen)
                {
                    throw new EndOfStreamException("Truncated CameraFrame JPEG payload");
                }

                return new CameraFramePacket
                {
                    playerId = playerId,
                    camLocalPos = camPos,
                    camLocalRot = camRot,
                    verticalFovDegrees = vFov,
                    aspect = aspect,
                    jpegBytes = jpegBytes
                };
            }
        }
    }

    [Serializable]
    public struct ArrowAnnotationPacket
    {
        public string id;
        public Vector3 startLocal;
        public Vector3 endLocal;
        public Color32 color;

        public static byte[] Serialize(ArrowAnnotationPacket packet)
        {
            using (var ms = new MemoryStream(64))
            using (var writer = new BinaryWriter(ms))
            {
                writer.Write(packet.id ?? Guid.NewGuid().ToString("N").Substring(0, 8));
                writer.Write(packet.startLocal.x);
                writer.Write(packet.startLocal.y);
                writer.Write(packet.startLocal.z);
                writer.Write(packet.endLocal.x);
                writer.Write(packet.endLocal.y);
                writer.Write(packet.endLocal.z);
                writer.Write(packet.color.r);
                writer.Write(packet.color.g);
                writer.Write(packet.color.b);
                writer.Write(packet.color.a);
                return ms.ToArray();
            }
        }

        public static ArrowAnnotationPacket Deserialize(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var reader = new BinaryReader(ms))
            {
                return new ArrowAnnotationPacket
                {
                    id = reader.ReadString(),
                    startLocal = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    endLocal = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    color = new Color32(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte())
                };
            }
        }
    }

    [Serializable]
    public struct StrokeAnnotationPacket
    {
        public string id;
        public Color32 color;
        public float width;
        public Vector3[] localPoints;

        public static byte[] Serialize(StrokeAnnotationPacket packet)
        {
            int count = packet.localPoints != null ? Mathf.Min(packet.localPoints.Length, 512) : 0;
            using (var ms = new MemoryStream(32 + count * 12))
            using (var writer = new BinaryWriter(ms))
            {
                writer.Write(packet.id ?? Guid.NewGuid().ToString("N").Substring(0, 8));
                writer.Write(packet.color.r);
                writer.Write(packet.color.g);
                writer.Write(packet.color.b);
                writer.Write(packet.color.a);
                writer.Write(packet.width > 0f ? packet.width : 0.015f);
                writer.Write(count);
                for (int i = 0; i < count; i++)
                {
                    Vector3 p = packet.localPoints[i];
                    writer.Write(p.x);
                    writer.Write(p.y);
                    writer.Write(p.z);
                }
                return ms.ToArray();
            }
        }

        public static StrokeAnnotationPacket Deserialize(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var reader = new BinaryReader(ms))
            {
                string id = reader.ReadString();
                Color32 color = new Color32(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte());
                float width = reader.ReadSingle();
                int count = reader.ReadInt32();
                if (count < 0 || count > 512)
                {
                    throw new InvalidDataException($"Invalid StrokeAnnotation point count: {count}");
                }
                Vector3[] points = new Vector3[count];
                for (int i = 0; i < count; i++)
                {
                    points[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                }
                return new StrokeAnnotationPacket
                {
                    id = id,
                    color = color,
                    width = width,
                    localPoints = points
                };
            }
        }
    }

    [Serializable]
    public struct ModelSpawnPacket
    {
        public string modelId;
        public string modelName;
        public byte format; // 0 = GLB, 1 = OBJ, 2 = SampleChair
        public Vector3 localPosition;
        public Quaternion localRotation;
        public float scale;
        public byte[] fileBytes;

        public static byte[] Serialize(ModelSpawnPacket packet)
        {
            int len = packet.fileBytes != null ? packet.fileBytes.Length : 0;
            using (var ms = new MemoryStream(96 + len))
            using (var writer = new BinaryWriter(ms))
            {
                writer.Write(packet.modelId ?? Guid.NewGuid().ToString("N").Substring(0, 8));
                writer.Write(packet.modelName ?? "Model");
                writer.Write(packet.format);
                writer.Write(packet.localPosition.x);
                writer.Write(packet.localPosition.y);
                writer.Write(packet.localPosition.z);
                writer.Write(packet.localRotation.x);
                writer.Write(packet.localRotation.y);
                writer.Write(packet.localRotation.z);
                writer.Write(packet.localRotation.w);
                writer.Write(packet.scale > 0.0001f ? packet.scale : 1.0f);
                writer.Write(len);
                if (len > 0)
                {
                    writer.Write(packet.fileBytes, 0, len);
                }
                return ms.ToArray();
            }
        }

        public static ModelSpawnPacket Deserialize(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var reader = new BinaryReader(ms))
            {
                string id = reader.ReadString();
                string name = reader.ReadString();
                byte fmt = reader.ReadByte();
                Vector3 pos = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                Quaternion rot = PosePacket.ReadSafeQuaternion(reader);
                float scale = reader.ReadSingle();
                int len = reader.ReadInt32();
                if (len < 0 || len > 31 * 1024 * 1024)
                {
                    throw new InvalidDataException($"Invalid ModelSpawn payload size: {len}");
                }
                byte[] bytes = len > 0 ? reader.ReadBytes(len) : Array.Empty<byte>();
                if (bytes.Length != len)
                {
                    throw new EndOfStreamException("Truncated ModelSpawn payload");
                }
                return new ModelSpawnPacket
                {
                    modelId = id,
                    modelName = name,
                    format = fmt,
                    localPosition = pos,
                    localRotation = rot,
                    scale = scale > 0.0001f ? scale : 1.0f,
                    fileBytes = bytes
                };
            }
        }
    }

    [Serializable]
    public struct ModelPosePacket
    {
        public string modelId;
        public Vector3 localPosition;
        public Quaternion localRotation;
        public float scale;

        public static byte[] Serialize(ModelPosePacket packet)
        {
            using (var ms = new MemoryStream(64))
            using (var writer = new BinaryWriter(ms))
            {
                writer.Write(packet.modelId ?? string.Empty);
                writer.Write(packet.localPosition.x);
                writer.Write(packet.localPosition.y);
                writer.Write(packet.localPosition.z);
                writer.Write(packet.localRotation.x);
                writer.Write(packet.localRotation.y);
                writer.Write(packet.localRotation.z);
                writer.Write(packet.localRotation.w);
                writer.Write(packet.scale > 0.0001f ? packet.scale : 1.0f);
                return ms.ToArray();
            }
        }

        public static ModelPosePacket Deserialize(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var reader = new BinaryReader(ms))
            {
                return new ModelPosePacket
                {
                    modelId = reader.ReadString(),
                    localPosition = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    localRotation = PosePacket.ReadSafeQuaternion(reader),
                    scale = reader.ReadSingle()
                };
            }
        }
    }

    public static class PacketFramer
    {
        public const int DefaultTcpPort = 9050;
        public const int DefaultUdpDiscoveryPort = 9051;
        public const string DiscoveryBeaconMessage = "MRUK_SPECTATOR_BEACON";

        public static byte[] WrapPacket(PacketType type, byte[] payload)
        {
            int payloadLength = payload != null ? payload.Length : 0;
            byte[] framed = new byte[5 + payloadLength];

            // 4-byte payload length (big endian)
            framed[0] = (byte)((payloadLength >> 24) & 0xFF);
            framed[1] = (byte)((payloadLength >> 16) & 0xFF);
            framed[2] = (byte)((payloadLength >> 8) & 0xFF);
            framed[3] = (byte)(payloadLength & 0xFF);

            // 1-byte packet type
            framed[4] = (byte)type;

            if (payloadLength > 0)
            {
                Buffer.BlockCopy(payload, 0, framed, 5, payloadLength);
            }

            return framed;
        }

        public static byte[] WrapString(PacketType type, string message)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(message ?? string.Empty);
            return WrapPacket(type, utf8);
        }

        public static bool TryReadPacket(Stream stream, out PacketType type, out byte[] payload)
        {
            type = PacketType.Ping;
            payload = null;

            byte[] header = new byte[5];
            int read = ReadExact(stream, header, 0, 5);
            if (read < 5) return false;

            int payloadLength = (header[0] << 24) | (header[1] << 16) | (header[2] << 8) | header[3];
            type = (PacketType)header[4];

            if (payloadLength < 0 || payloadLength > 32 * 1024 * 1024) // 32MB sanity cap
            {
                throw new InvalidDataException($"Invalid packet size: {payloadLength}");
            }

            payload = new byte[payloadLength];
            if (payloadLength > 0)
            {
                int payloadRead = ReadExact(stream, payload, 0, payloadLength);
                if (payloadRead < payloadLength) return false;
            }

            return true;
        }

        private static int ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            int totalRead = 0;
            while (totalRead < count)
            {
                int read = stream.Read(buffer, offset + totalRead, count - totalRead);
                if (read <= 0) break;
                totalRead += read;
            }
            return totalRead;
        }
    }
}
