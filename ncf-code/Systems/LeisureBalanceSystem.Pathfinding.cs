// <copyright file="LeisureBalanceSystem.Pathfinding.cs" company="River-Mochi">
// Copyright (c) 2026 River-Mochi. All rights reserved.
// Licensed under the GNU General Public License v3.0 or later,
// with the Cities: Skylines II Linking Exception.
// See LICENSE and LICENSE-EXCEPTION in the project root.
// This notice MUST be kept with copies or substantial portions of this code.
// ================= </copyright> ======================

// Vanilla 1.7 leisure selection uses store fill, rather than the service
// price paid after arrival. Strengthen that existing destination preference
// only while leisure shops have excess service.

using CS2Shared.RiverMochi;
using Game.Prefabs;
using Unity.Entities;
using Unity.Mathematics;

namespace NoCustomersFix.Systems
{
    public partial class LeisureBalanceSystem
    {
        // Keep travel, venue type, capacity, and district choice meaningful.
        private const float kMediumStoreFillScale = 1.5f;
        private const float kStrongStoreFillScale = 2.5f;

        private EntityQuery m_LeisurePathfindParametersQuery;
        private Entity m_PathfindParametersEntity = Entity.Null;
        private float2 m_BaselineStoreFillPenalty;
        private float2 m_LastAppliedStoreFillPenalty;
        private bool m_HasStoreFillBaseline;
        private bool m_StoreFillAppliedByUs;
        private int m_LastLoggedStoreFillMode = -1;

        private void ApplyDestinationBias(LeisurePressure pressure)
        {
            if (!Mod.LeisureDestinationBiasEnabled ||
                m_LeisurePathfindParametersQuery.CalculateEntityCount() != 1)
            {
                return;
            }

            Entity entity = m_LeisurePathfindParametersQuery.GetSingletonEntity();
            LeisurePathfindParametersData parameters =
                EntityManager.GetComponentData<LeisurePathfindParametersData>(entity);
            float2 current = parameters.m_StoreFillPenalty;
            RefreshStoreFillBaseline(entity, current);

            // An unusual baseline may belong to another mod. Leave it alone.
            if (m_BaselineStoreFillPenalty.x >= 0f ||
                m_BaselineStoreFillPenalty.y <= 0f)
            {
                return;
            }

            int mode = ShouldUseStrongMode(pressure) ? 2 :
                pressure.StrongCount > 0 || pressure.MediumCount > 0 ? 1 : 0;
            float scale = mode == 2 ? kStrongStoreFillScale :
                mode == 1 ? kMediumStoreFillScale : 1f;
            float2 desired = m_BaselineStoreFillPenalty * scale;

            if (current.x != desired.x || current.y != desired.y)
            {
                parameters.m_StoreFillPenalty = desired;
                EntityManager.SetComponentData(entity, parameters);
            }

            m_LastAppliedStoreFillPenalty = desired;
            m_StoreFillAppliedByUs = mode != 0;

            if (mode != m_LastLoggedStoreFillMode)
            {
                m_LastLoggedStoreFillMode = mode;
                LogUtils.Info(
                    "[NCF-LEISURE-DESTINATION] " +
                    $"mode={mode} eligible={pressure.EligibleCount} " +
                    $"medium={pressure.MediumCount} strong={pressure.StrongCount} " +
                    $"storeFill=({current.x:F0},{current.y:F0})->" +
                    $"({desired.x:F0},{desired.y:F0}) " +
                    $"baseline=({m_BaselineStoreFillPenalty.x:F0}," +
                    $"{m_BaselineStoreFillPenalty.y:F0})");
            }
        }

        private void RefreshStoreFillBaseline(Entity entity, float2 current)
        {
            if (!m_HasStoreFillBaseline || entity != m_PathfindParametersEntity)
            {
                m_PathfindParametersEntity = entity;
                m_BaselineStoreFillPenalty = current;
                m_LastAppliedStoreFillPenalty = current;
                m_HasStoreFillBaseline = true;
                m_StoreFillAppliedByUs = false;
                m_LastLoggedStoreFillMode = -1;
                return;
            }

            if (m_StoreFillAppliedByUs &&
                current.x == m_LastAppliedStoreFillPenalty.x &&
                current.y == m_LastAppliedStoreFillPenalty.y)
            {
                return;
            }

            // When another mod changes the parameter, its value becomes the
            // baseline; NCF will restore only its own subsequent write.
            if (current.x != m_BaselineStoreFillPenalty.x ||
                current.y != m_BaselineStoreFillPenalty.y)
            {
                m_BaselineStoreFillPenalty = current;
                m_LastAppliedStoreFillPenalty = current;
                m_StoreFillAppliedByUs = false;
                m_LastLoggedStoreFillMode = -1;
            }
        }

        private void RestoreDestinationBiasIfOwned()
        {
            if (!m_HasStoreFillBaseline || !m_StoreFillAppliedByUs ||
                m_PathfindParametersEntity == Entity.Null ||
                !EntityManager.Exists(m_PathfindParametersEntity) ||
                !EntityManager.HasComponent<LeisurePathfindParametersData>(
                    m_PathfindParametersEntity))
            {
                return;
            }

            LeisurePathfindParametersData parameters =
                EntityManager.GetComponentData<LeisurePathfindParametersData>(
                    m_PathfindParametersEntity);
            float2 current = parameters.m_StoreFillPenalty;
            if (current.x == m_LastAppliedStoreFillPenalty.x &&
                current.y == m_LastAppliedStoreFillPenalty.y)
            {
                parameters.m_StoreFillPenalty = m_BaselineStoreFillPenalty;
                EntityManager.SetComponentData(m_PathfindParametersEntity, parameters);
                LogUtils.Info(
                    "[NCF-LEISURE-DESTINATION] restored " +
                    $"storeFill=({current.x:F0},{current.y:F0})->" +
                    $"({m_BaselineStoreFillPenalty.x:F0}," +
                    $"{m_BaselineStoreFillPenalty.y:F0})");
            }

            m_StoreFillAppliedByUs = false;
        }

        private void ResetDestinationBiasState()
        {
            m_PathfindParametersEntity = Entity.Null;
            m_BaselineStoreFillPenalty = default;
            m_LastAppliedStoreFillPenalty = default;
            m_HasStoreFillBaseline = false;
            m_StoreFillAppliedByUs = false;
            m_LastLoggedStoreFillMode = -1;
        }
    }
}
